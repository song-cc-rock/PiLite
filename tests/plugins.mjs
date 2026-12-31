import assert from 'node:assert/strict'
import { execFileSync, spawn } from 'node:child_process'
import { once } from 'node:events'
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { createInterface } from 'node:readline'
import { pathToFileURL } from 'node:url'
import { createServer } from 'node:http'

const runtime = resolve(process.argv[2] || 'src-tauri/agent')
const {activePlugins, install} = await import(pathToFileURL(join(runtime,'plugins.mjs')))
const home = mkdtempSync(join(tmpdir(),'pilite plugins '))
const cwd = join(home, 'project'), pkg = join(home, 'plugin'), index = join(home, 'plugins.json')
const marker = join(home,'ran')
let requests = 0, failure
const server = createServer(async (req,res) => {
  try {
    let raw = ''
    for await (const part of req) raw += part
    const data = JSON.parse(raw)
    const names = data.tools.map(t => t.function.name).sort()
    assert.deepEqual(names, ['plugin_test','read'])
    const first = ++requests === 1
    if (!first) assert.match(raw,/plugin result/)
    res.setHeader('Content-Type','text/event-stream')
    const send = (delta,finish_reason=null) => res.write('data: '+JSON.stringify({id:'plugin',model:'mock',object:'chat.completion.chunk',choices:[{index:0,delta,finish_reason}]})+'\n\n')
    send(first ? {role:'assistant',tool_calls:[{index:0,id:'call_x',type:'function',function:{name:'plugin_test',arguments:'{}'}}]} : {role:'assistant',content:'done'})
    send({},first?'tool_calls':'stop'); res.end('data: [DONE]\n\n')
  } catch(e) { failure=e;res.writeHead(400);res.end('error') }
})
async function run(enabled) {
  const pi=spawn(process.execPath,[join(runtime,'session.mjs'),'--no-extensions','--tools','read'],{cwd,windowsHide:true,stdio:['pipe','pipe','inherit'],env:{
    SystemRoot:process.env.SystemRoot,PATH:process.env.PATH,USERPROFILE:home, HOME:home,TEMP:home,TMP:home,PI_OFFLINE:'1',
    PI_CODING_AGENT_DIR:join(home,'agent'), PILITE_APPROVAL:'ask', PILITE_PLUGIN_FILE:index,
    PILITE_PROVIDER:JSON.stringify({api:'openai-completions',baseUrl:`http://127.0.0.1:${server.address().port}/v1`,models:['mock']})}})
  const closed = once(pi,'close')
  const timeout = setTimeout(()=>pi.kill(),20000)
  const send = v=>pi.stdin.write(JSON.stringify(v)+'\n')
  let seen=false, approval=false
  try {
    send({type:'set_model',provider:'pilite',modelId:'mock'})
    for await (const line of createInterface({input:pi.stdout})) {
      const e=JSON.parse(line)
      if(e.type==='response') {
        assert(e.success,e.error)
        if(e.command==='set_model') send({type:'get_commands'})
        if(e.command==='get_commands') {
          const names=e.data.commands.map(c=>c.name)
          for(const name of ['hello-plugin','skill:package-skill','package-prompt']) assert.equal(names.includes(name),enabled,names.join(','))
          seen=true
          if(!enabled) break
          send({type:'prompt',message:'use plugin'})
        }
      } else if(e.type==='extension_ui_request' && e.method==='confirm') {
        assert.match(e.title,/plugin_test/); approval=true
        send({type:'extension_ui_response',id:e.id,confirmed:true})
      } else if(e.type==='agent_settled') break
    }
    if(failure) throw failure
    assert(seen);assert.equal(approval,enabled)
  } finally { clearTimeout(timeout);pi.kill();await closed }
}
try {
  for(const folder of [cwd, join(pkg,'extensions'),join(pkg,'skills','package-skill'),join(pkg,'prompts')]) mkdirSync(folder,{recursive:true})
  writeFileSync(join(pkg,'package.json'),JSON.stringify({name:'sample-plugin',version:'1.2.3',pi:{extensions:['extensions/test.ts'],skills:['skills'],prompts:['prompts']}}))
  writeFileSync(join(pkg,'extensions/test.ts'),`import {writeFileSync} from 'node:fs';export default function(pi:any){
    writeFileSync(${JSON.stringify(marker)},'loaded');
    pi.registerCommand('hello-plugin',{description:'test',handler:async()=>{}});
    pi.registerTool({name:'plugin_test',label:'test',description:'test',parameters:{type:'object',properties:{}},execute:async()=>({content:[{type:'text',text:'plugin result'}],details:{}})})
  }`)
  writeFileSync(join(pkg,'skills/package-skill/SKILL.md'),'---\nname: package-skill\ndescription: test\n---\ntest')
  writeFileSync(join(pkg,'prompts/package-prompt.md'),'test')
  const p = JSON.parse(execFileSync(process.execPath,[join(runtime,'plugins.mjs'),pkg],{cwd:home,encoding:'utf8'}))
  assert.equal(p.Version,'1.2.3');assert.equal(p.Extensions.length,1);assert(!existsSync(marker))
  await assert.rejects(install('npm:foo && echo test',home))
  await assert.rejects(install('git:file:///foo',home))
  const save = list => writeFileSync(index,JSON.stringify(list))
  save([{...p,Enabled:true},{...p,Enabled:false,Project:cwd}])
  assert.equal(activePlugins(index,home).length,1);assert.equal(activePlugins(index,cwd).length,0)
  server.listen(0,'127.0.0.1');await once(server,'listening')
  await run(false);assert(!existsSync(marker))
  const Id='a'.repeat(32);mkdirSync(join(home,Id))
  save([{...p,Id,Enabled:true,Project:cwd}]);await run(true)
  assert(existsSync(marker));assert.equal(requests,2)
  assert.deepEqual(JSON.parse(readFileSync(join(home,Id,'status.json'),'utf8')),{Tools:['plugin_test'],Commands:['hello-plugin'],Errors:[]})
  console.log('Pi Packages: metadata discovery, scope overrides, disabled packages, extension commands, skills, prompts, tools and approvals passed')
} finally {server.close();server.closeAllConnections();rmSync(home,{recursive:true,force:true})}
