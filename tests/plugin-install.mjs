// A loopback npm registry: exercise the real installer without downloading third-party code.
import assert from 'node:assert/strict'
import { execFile, execFileSync } from 'node:child_process'
import { promisify } from 'node:util'
import { once } from 'node:events'
import { existsSync, mkdtempSync, mkdirSync, rmSync, writeFileSync, readFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { createServer } from 'node:http'
import { createHash } from 'node:crypto'

const runtime = resolve(process.argv[2] || 'runtime')
const home = mkdtempSync(join(tmpdir(),'pilite npm '))
const server = createServer()
try {
  const folder=join(home,'package'),slot=join(home,'slot')
  mkdirSync(folder);mkdirSync(slot)
  const meta={name:'pilite-fixture',version:'1.2.3',pi:{extensions:['index.js']},scripts:{postinstall:'node postinstall.js'}}
  writeFileSync(join(folder,'package.json'),JSON.stringify(meta))
  writeFileSync(join(folder,'index.js'),'throw Error("must not run during install")')
  writeFileSync(join(folder,'postinstall.js'),`require('node:fs').writeFileSync('unexpected','1')`)
  execFileSync('tar',['-czf','package.tgz','package'],{cwd:home})
  const data=readFileSync(join(home,'package.tgz'))
  server.listen(0,'127.0.0.1');await once(server,'listening')
  const registry=`http://127.0.0.1:${server.address().port}/`
  meta.dist={tarball:registry+'fixture.tgz',shasum:createHash('sha1').update(data).digest('hex')}
  server.on('request',(req,res)=>{
    if(req.url==='/fixture.tgz') return res.end(data)
    res.setHeader('Content-Type','application/json')
    res.end(JSON.stringify({name:meta.name,'dist-tags':{latest:meta.version},versions:{[meta.version]:meta}}))
  })
  const {stdout}=await promisify(execFile)(process.execPath,[join(runtime,'plugins.mjs'),'npm:pilite-fixture@1.2.3'],{
    cwd:slot,timeout:30000,windowsHide:true,env:{PATH:process.env.PATH,SystemRoot:process.env.SystemRoot,COMSPEC:process.env.COMSPEC,
      USERPROFILE:home,HOME:home,APPDATA:home,LOCALAPPDATA:home,TEMP:home,TMP:home,npm_config_registry:registry,npm_config_cache:join(home,'cache')}})
  const result=JSON.parse(stdout)
  assert.equal(result.Version,meta.version); assert.equal(result.Name,meta.name)
  assert.equal(result.Extensions.length,1);assert(result.Root.startsWith(slot));assert(!existsSync(join(result.Root,'unexpected')))
  console.log('Pi npm installation passed: pinned version, isolated path, scripts disabled')
} finally {server.close();server.closeAllConnections();rmSync(home,{recursive:true,force:true})}
