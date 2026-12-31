// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, beforeEach, expect, test, vi } from 'vitest'
import { TooltipLayer } from '../ui/Tooltip'

beforeEach(() => { vi.useFakeTimers() })
afterEach(() => {
  cleanup()
  vi.useRealTimers()
})
const tick = (ms = 500) => act(() => vi.advanceTimersByTimeAsync(ms))
const tip = () => screen.queryByRole('tooltip')

test('hover is delayed, uses the closest label and never interferes with a click or web preview', async () => {
  const action = vi.fn()
  render(<>
    <TooltipLayer />
    <div data-tip="project/path">
      <button aria-label="搜索会话 (Ctrl+K)" onClick={action}><svg><path /></svg></button>
      <a data-web-link href="#"><img alt="site" data-tip="badge" /></a>
    </div>
  </>)
  const button = screen.getByRole('button')
  const icon = button.querySelector('path')!
  fireEvent.pointerOver(icon)
  await tick(200)
  expect(tip()).toBeNull()
  fireEvent.pointerOut(icon)
  await tick()
  expect(tip()).toBeNull()
  fireEvent.pointerOver(icon)
  await tick()
  expect(tip()?.querySelector('span')?.textContent).toBe('搜索会话')
  expect(tip()?.querySelector('kbd')?.textContent).toBe('Ctrl+K')
  fireEvent.pointerDown(icon)
  fireEvent.click(icon)
  expect(action).toHaveBeenCalledOnce()
  expect(tip()).toBeNull()
  fireEvent.pointerOver(screen.getByAltText('site'))
  await tick()
  expect(tip()).toBeNull()
})

test('keyboard focus describes the trigger, supports Escape and respects existing descriptions', async () => {
  render(<><TooltipLayer /><button data-tip="full path" aria-describedby="existing">file</button></>)
  const button = screen.getByRole('button')
  fireEvent.keyDown(document, { key: 'Tab' })
  act(() => button.focus())
  await tick(100)
  const bubble = screen.getByRole('tooltip')
  expect(bubble.textContent).toBe('full path')
  expect(button.getAttribute('aria-describedby')).toBe(`existing ${bubble.id}`)
  fireEvent.keyDown(button, { key: 'Escape' })
  expect(tip()).toBeNull()
  expect(button.getAttribute('aria-describedby')).toBe('existing')
  expect(document.activeElement).toBe(button)
})

test('modal and portal controls update in place; scroll, hiding and unmounting dismiss the tip', async () => {
  const view = (value: string, hidden = false) => <>
    <TooltipLayer />
    <dialog open hidden={hidden}>{value ? <button disabled aria-label={value} /> : null}</dialog>
  </>
  const { rerender } = render(view('42%'))
  const button = screen.getByRole('button')
  fireEvent.pointerOver(button)
  await tick()
  expect(tip()?.closest('dialog')).toBe(screen.getByRole('dialog'))
  rerender(view('64%'))
  await tick(0)
  expect(tip()?.textContent).toBe('64%')
  fireEvent.scroll(screen.getByRole('dialog'))
  expect(tip()).toBeNull()
  fireEvent.pointerOver(button)
  await tick()
  rerender(view('64%', true))
  await tick(0)
  expect(document.querySelector('[role=tooltip]')).toBeNull()
  rerender(view('64%'))
  fireEvent.pointerOver(button)
  await tick()
  expect(tip()).toBeTruthy()
  rerender(view(''))
  await tick(0)
  expect(tip()).toBeNull()
})

test('SVG chart hints use their group label and stay within window edges', async () => {
  render(<><TooltipLayer /><svg><g role="img" aria-label="Weekly · 5 Token"><rect /></g></svg></>)
  const part = screen.getByRole('img')
  vi.spyOn(part, 'getBoundingClientRect').mockReturnValue(new DOMRect(innerWidth - 2, 0, 2, 10))
  fireEvent.pointerOver(part.querySelector('rect')!)
  await tick()
  expect(tip()?.textContent).toBe('Weekly · 5 Token')
  expect(tip()?.style.top).toBe('18px')
  expect(tip()?.style.left).toBe(`${innerWidth - 8}px`)
  fireEvent.resize(window)
  expect(tip()).toBeNull()
})
