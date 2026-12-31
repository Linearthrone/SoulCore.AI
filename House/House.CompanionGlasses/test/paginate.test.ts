import assert from 'node:assert/strict'
import { test } from 'node:test'
import { LINE_HEIGHT, paginate } from '../src/glasses/paginate.ts'

// The body container on G2 is 576x240 with 4px padding.
const BODY = { width: 568, height: 232 }
const MAX_LINES = Math.floor(BODY.height / LINE_HEIGHT)

test('a short reply is one page', () => {
  assert.deepEqual(paginate('Hello, love.', BODY), ['Hello, love.'])
})

test('empty input still yields one renderable page', () => {
  assert.deepEqual(paginate('', BODY), [''])
  assert.deepEqual(paginate('   \n  ', BODY), [''])
})

test('single newlines are preserved so a list keeps its shape', () => {
  const pages = paginate('Three things:\n- one\n- two\n- three', BODY)
  assert.equal(pages.length, 1)
  assert.equal(pages[0], 'Three things:\n- one\n- two\n- three')
})

test('a long reply splits into pages that each fit the container', () => {
  const sentence = 'Victoria keeps the house running while you are away. '
  const pages = paginate(sentence.repeat(40), BODY)
  assert.ok(pages.length > 1, 'expected more than one page')
  for (const page of pages) {
    assert.ok(page.split('\n').length <= MAX_LINES, 'page has too many hard lines')
    assert.ok(new TextEncoder().encode(page).length <= 900, 'page exceeds the container byte cap')
  }
})

test('pagination loses no words', () => {
  const source = Array.from({ length: 300 }, (_, i) => `word${i}`).join(' ')
  const pages = paginate(source, BODY)
  assert.ok(pages.length > 1)
  assert.deepEqual(pages.join(' ').split(/\s+/), source.split(' '))
})

test('a single unbroken line longer than a page is split, not clipped', () => {
  const pages = paginate('x'.repeat(4000), BODY)
  assert.ok(pages.length > 1)
  assert.equal(pages.join('').length, 4000)
})

test('runs of blank lines collapse instead of wasting rows', () => {
  const pages = paginate('First.\n\n\n\n\nSecond.', BODY)
  assert.deepEqual(pages, ['First.\n\nSecond.'])
})

test('CRLF from a Windows Host does not leak stray characters', () => {
  assert.deepEqual(paginate('one\r\ntwo', BODY), ['one\ntwo'])
})
