// @vitest-environment jsdom
import { afterEach, expect, test, vi } from 'vitest'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { GitMenu } from '../ui/workspaceGit'

afterEach(cleanup)

function menu() {
  const run = vi.fn()
  const index = {
    current: 'main', top: true, changes: {}, added: 0, deleted: 0, ignored: [],
    branches: { main: '', feature: '', fix: '' },
    trees: [
      { path: '/project', name: 'main', branch: 'main', current: true },
      { path: '/worktrees/fix', name: 'fix', branch: 'fix', current: false },
    ],
  }
  render(<GitMenu index={index} run={run} locked={false} canOpen warning="" />)
  return run
}

const click = (name: string) => fireEvent.click(screen.getByText(name))
const change = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })

test('branch search switches free branches and opens occupied branches in their own folder', () => {
  const run = menu()
  change('搜索分支…', 'FEAT')
  expect(screen.queryByText('main')).toBeNull()
  click('feature')
  expect(run).toHaveBeenCalledWith('switchBranch', 'feature')
  change('搜索分支…', '')
  click('fix')
  expect(run).toHaveBeenCalledWith('openWorktree', '/worktrees/fix')
})

test('creating a branch does not switch or create a worktree', () => {
  const run = menu()
  click('新建分支…')
  change('新分支名', 'topic')
  change('基于分支', 'feature')
  click('创建')
  expect(run.mock.calls).toEqual([['createBranch', 'topic', 'feature', false, true]])
})

test('worktrees can use a free local branch and opt out of opening', () => {
  const run = menu()
  click('工作树')
  expect(screen.getByText('/worktrees/fix')).toBeTruthy()
  click('新建工作树…')
  change('分支来源', 'existing')
  expect(screen.getByLabelText('本地分支').textContent).toBe('feature')
  click('创建后自动打开')
  click('创建')
  expect(run.mock.calls).toEqual([['createWorktree', 'feature', undefined, true, false]])
})
