import { execFileSync } from 'node:child_process';
import { writeFileSync } from 'node:fs';

// 本地预览：node .github/release-notes.mjs v0.2.25
const [, , tag, output] = process.argv;
const stable = /^v\d+\.\d+\.\d+$/;
if (!stable.test(tag)) throw new Error('需要正式版本标签，例如 v0.2.25');

function git(...args) {
  return execFileSync('git', args, { encoding: 'utf8' }).trim().split(/\r?\n/);
}

// 仅使用当前标签可达的正式版，重跑旧版本时不受后续发布影响。
const ref = `refs/tags/${tag}`;
const tags = git('tag', '--merged', ref, '--sort=version:refname').filter(t => stable.test(t));
const previous = tags[tags.indexOf(tag) - 1];
const range = previous ? `refs/tags/${previous}..${ref}` : ref;
const subjects = git('log', '--no-merges', '--reverse', '--format=%s', range, '--');
const changes = new Set();
for (const subject of subjects) {
  const text = subject
    .replace(/^(?:feat|fix|perf|refactor|docs|style|build|ci|test|chore)(?:\([^)]+\))?!?[:：]\s*/i, '')
    .replace(/^发布\s*(?:PiLite\s*)?v\d+\.\d+\.\d+[：:，,\s]*/i, '')
    .replace(/，发布\s*v\d+\.\d+\.\d+$/, '');
  // 按独立动作分条，保留“修复 A、B 和 C”等并列宾语。
  for (const part of text.split(/[；。]|，(?=新增|支持|修复|修正|优化|调整|移除|简化|精简|隐藏|恢复|改为|更新弹窗|继续时)/)) {
    const line = part.trim();
    if (line) changes.add(/[.!?！？]$/.test(line) ? line : `${line}。`);
  }
}
if (!changes.size) changes.add(previous ? `与 ${previous} 相比没有新的代码提交。` : '首次发布 PiLite。');
const notes = `## 本次更新\n\n${Array.from(changes, line => `- ${line}`).join('\n')}\n`;
if (output) writeFileSync(output, notes);
else process.stdout.write(notes);
