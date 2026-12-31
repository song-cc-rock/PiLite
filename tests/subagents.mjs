import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { createServer } from 'node:http'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { createInterface } from 'node:readline'

const cwd = mkdtempSync(join(tmpdir(), 'pilite-workers-'))
writeFileSync(join(cwd, 'sample.txt'), 'isolated file')
let failure, done, approvedRead, stopped, peak = 0, running = 0, queued = 0
const server = createServer(async (req, res) => {
  try {
    let raw = ''
    for await (const part of req.setEncoding('utf8')) raw += part
    const {messages, tools, model} = JSON.parse(raw)
    const names = tools.map(t => t.function.name).sort()
    const results = messages.filter(m => m.role === 'tool')
    const call = (name, args, index) => ({index, id:'call_'+index, type:'function', function:{name, arguments:JSON.stringify(args)}})
    let delta
    if (names.includes('Agent')) {
      assert.equal(model,'mock')
      if (!results.length) delta = {tool_calls: ['read file','cancel task','last task'].map((task,i)=>call('Agent',{agent:i===2?'custom':'explore',task},i))}
      else {
        assert.equal(results.length,3)
        assert.deepEqual(tools.find(t => t.function.name === 'Agent').function.parameters.properties.agent.enum,['explore','custom'])
        assert.match(JSON.stringify(results[0]),/read successful/)
        assert.match(JSON.stringify(results[1]),/子代理已停止/)
        assert.match(JSON.stringify(results[2]),/custom successful/)
        delta = {content:'summary'}
        done = true
      }
    } else {
      assert(!raw.includes('parent only'))
      assert.deepEqual(names,raw.includes('last task') ? ['read','write'] : ['read'])
      assert.match(raw,/role instructions/)
      if (raw.includes('last task')) {
        assert.equal(model,'alternate')
        if (!results.length) delta = {tool_calls:[call('write',{path:'sample.txt',content:'denied'},0)]}
        else {
          assert.match(JSON.stringify(results), /未获用户授权/)
          delta = {content:'custom successful'}
        }
      } else if (raw.includes('cancel task')) {
        running++; peak = Math.max(peak,running)
        res.on('close',()=>running--)
        return
      } else if (!results.length) {
        running++; peak = Math.max(peak,running)
        await new Promise(r=>setTimeout(r,180))
        running--
        delta = {tool_calls:[call('read',{path:'sample.txt'},0)]}
      } else {
        assert.match(JSON.stringify(results),/isolated file/)
        delta = {content:'read successful'}
      }
    }
    res.setHeader('Content-Type','text/event-stream')
    const send = (delta,finish_reason=null)=>res.write('data: '+JSON.stringify({id:'mock',model,object:'chat.completion.chunk',choices:[{index:0,delta,finish_reason}],usage:{prompt_tokens:10,completion_tokens:5}})+'\n\n')
    send({role:'assistant',...delta});send({},delta.tool_calls?'tool_calls':'stop');res.end('data: [DONE]\n\n')
  } catch(e) { failure ??= e; res.writeHead(400);res.end('mock validation failed') }
})
server.listen(0,'127.0.0.1'); await once(server,'listening')
const roles=['explore','custom'].map(Id=>({Id, Name:Id, Description:'test', Prompt:'role instructions', Enabled:true,
  Model:Id==='custom'?'pilite/alternate':'', Tools:Id==='custom'?['read','write','grep','Agent']:['read','write','Agent']}))
roles.push({Id:'disabled',Enabled:false})
const pi=spawn(process.execPath,[resolve(process.argv[2] || 'src-tauri/agent','session.mjs'),'--no-extensions','--no-skills','--tools','read,write'],{cwd,windowsHide:true,stdio:['pipe','pipe','inherit'],env:{
  SystemRoot:process.env.SystemRoot, PATH:process.env.PATH, USERPROFILE:cwd,HOME:cwd,TEMP:cwd,TMP:cwd,PI_OFFLINE:'1',
  PI_CODING_AGENT_DIR:join(cwd,'agent'), PILITE_APPROVAL:'ask', PILITE_SUBAGENTS:JSON.stringify({Enabled:true,Limit:2,Roles:roles}),
  PILITE_PROVIDER:JSON.stringify({api:'openai-completions',baseUrl:`http://127.0.0.1:${server.address().port}/v1`,models:['mock','alternate']})
}})
const send = packet=>pi.stdin.write(JSON.stringify(packet)+'\n')
const timeout=setTimeout(()=>pi.kill(),20000)
const closed=once(pi,'close')
try {
  send({type:'set_model',provider:'pilite',modelId:'mock'})
  for await(const line of createInterface({input:pi.stdout})) {
    const e=JSON.parse(line)
    if(e.type==='response') {
      assert(e.success,e.error)
      if(e.command==='set_model') send({type:'prompt',message:'parent only'})
    } else if(e.type==='extension_ui_request' && e.method==='confirm') {
      if(e.title.includes('read')) approvedRead=true
      send({type:'extension_ui_response',id:e.id,confirmed:!e.title.includes('write')})
    } else if(e.type==='tool_execution_update') {
      if(e.partialResult.details.status==='排队中') queued++
      if(e.toolCallId==='call_1' && e.partialResult.details.status==='运行中' && !stopped) {
        stopped=true
        setTimeout(()=>send({type:'extension_ui_response',id:'pilite-stop:call_1'}),400)
      }
    } else if(e.type==='agent_settled') break
  }
  if(failure) throw failure
  assert(done && approvedRead && stopped && queued===1 && peak===2,JSON.stringify({done,approvedRead,stopped,queued,peak}))
  console.log('子代理 RPC 验证通过：并行、队列、独立模型与上下文、工具白名单、审批、单独停止和汇总。')
} finally { clearTimeout(timeout);pi.kill();await closed;server.close();server.closeAllConnections();rmSync(cwd,{recursive:true,force:true}) }
