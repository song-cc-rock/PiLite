'use strict';

const fs = require('node:fs');
const path = require('node:path');
const net = require('node:net');
const { execFileSync } = require('node:child_process');
const { getRunDir, isRecordProcess } = require('./app/node_modules/@agegr/pi-web/bin/run-records');

const host = '127.0.0.1';
const port = 30141;

// 端口相同还不够，监听进程也必须与当前 Pi 目录里的运行记录相符。
function canReuse() {
  const dir = getRunDir();
  if (!fs.existsSync(dir)) return false;
  const netstat = path.join(process.env.SystemRoot, 'System32', 'netstat.exe');
  const connections = execFileSync(netstat, ['-ano', '-p', 'tcp'], { windowsHide: true, encoding: 'utf8' });
  const listener = connections.split(/\r?\n/).map(line => line.trim().split(/\s+/))
    .find(([, local, remote]) => local === host + ':' + port && remote === '0.0.0.0:0');
  if (!listener) return false;
  const pid = Number(listener.at(-1));
  for (const name of fs.readdirSync(dir).filter(name => /^\d+\.json$/.test(name))) {
    let record;
    try {
      record = JSON.parse(fs.readFileSync(path.join(dir, name), 'utf8'));
    } catch {
      continue;
    }
    if (record?.hostname === host && record.port === port && record.nextPid === pid &&
        isRecordProcess(pid, 'next')) return true;
  }
  return false;
}

function start(selected) {
  // 宿主关闭或崩溃时管道断开，启动器退出后 Pi Web 通过自己的 IPC 关闭服务。
  process.stdin.on('end', () => process.exit(0)).resume();
  console.log('start ' + selected);
  process.argv = [process.execPath, require.resolve('./app/node_modules/@agegr/pi-web/bin/pi-web.js'),
    '--hostname', host, '--port', String(selected), '--no-open'];
  require(process.argv[1]);
}

const probe = net.createServer();
probe.once('error', error => {
  if (error.code !== 'EADDRINUSE' && error.code !== 'EACCES') throw error;
  if (canReuse()) {
    console.log('reuse ' + port);
    return;
  }
  // 其他服务占用默认端口时，由系统分配空闲端口。
  probe.listen(0, host);
});
probe.once('listening', () => {
  const selected = probe.address().port;
  probe.close(() => start(selected));
});
probe.listen(port, host);
