import { expect, test } from 'vitest'
import { edit, parseProvider } from '../src/settingsModels'

const sample = {
  ...edit(),
  id: 'qa',
  endpoint: 'https://qa.invalid/v1',
  models: 'a， b, a',
  secret: 'fake-only',
}

test('G04 provider IDs are unique, reserved names are case insensitive and existing IDs are immutable', () => {
  for (const id of ['QA', 'qA']) expect(() => parseProvider(sample, [id])).toThrow()
  const provider = parseProvider(sample, [])
  expect(provider.models).toEqual(['a', 'b'])
  expect(() => parseProvider({ ...edit(provider), id: 'replacement' }, [])).toThrow()
  expect(parseProvider(edit(provider), ['qa']).apiKey).toBe(sample.secret)
})

test('G04 changing endpoint cannot reuse old credentials or headers', () => {
  const old = parseProvider({ ...sample, headers: [['X-Test', 'fake-header']] }, [])
  const edited = edit(old)
  expect(edited.secret).toBe('')
  expect(parseProvider({ ...edited, endpoint: sample.endpoint + '/' }, [])).toEqual(old)
  const changed = { ...edited, endpoint: 'https://other.invalid/v1' }
  expect(() => parseProvider(changed, [])).toThrow()
  const next = parseProvider({ ...changed, headers: [] }, [])
  expect(next.apiKey).toBeUndefined()
  expect(next.headers).toEqual({})
  expect(parseProvider({ ...changed, headers: [], secret: 'replacement' }, []).apiKey).toBe('replacement')
})

test('G04 only HTTPS or local HTTP; reject invalid protocols, model IDs and malformed secrets', () => {
  for (const endpoint of ['http://localhost:4242/v1', 'http://127.0.0.1', 'http://[::1]:8080'])
    expect(parseProvider({ ...sample, endpoint, secret: '' }, []).apiKey).toBeUndefined()
  for (const endpoint of [
    'http://qa.invalid',
    'https://user:pass@qa.invalid',
    'https://qa.invalid?a=b',
    'https://qa.invalid/#x',
    'https:qa.invalid',
    'https://q\na.invalid',
    'http://localhost.example.org',
    'https://qa.invalid\\foo',
  ])
    expect(() => parseProvider({ ...sample, endpoint }, []), endpoint).toThrow()
  for (const item of [{ api: 'unknown' }, { models: ' , ' }, { models: 'a\nb' }, { secret: 'fake\nkey' }])
    expect(() => parseProvider({ ...sample, ...item }, [])).toThrow()
  for (const headers of [
    [
      ['X-Test', 'a'],
      ['x-test', 'b'],
    ],
    [['Bad Header', 'v']],
    [['X-Test', '\r\n']],
    [['X-Test', '']],
  ] as [string, string][][])
    expect(() => parseProvider({ ...sample, headers }, [])).toThrow()
})
