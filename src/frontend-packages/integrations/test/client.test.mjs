import { test } from 'node:test'
import assert from 'node:assert/strict'
import { IdentityClient, permits } from '../client/dist/index.js'

const issuer = 'https://issuer.test/'
const user = (sub = 'reader') => ({ profile: { iss: issuer, sub }, access_token: 'opaque' })
const config = {
  issuer, clientId: 'spa', callback: issuer, silentCallback: issuer, signedOut: issuer,
  resources: ['a','b'].map(scope => ({ scope, audience: scope, api: 'https://' + scope + '.test/' })),
}
const create = (overrides = {}) => new IdentityClient(config, () => ({
  signinRedirectCallback: async () => user(), signinSilent: async () => user(),
  removeUser: async () => {}, signoutRedirect: async () => {}, ...overrides,
}))
const reply = (resource, subject = 'reader') => Response.json({
  resource, issuer, subject, actor: 'user', permissions: resource === 'a' ? ['read','edit'] : ['read'],
})
const gate = { mode: 'all', permissions: ['read','edit'] }

test('a concurrent sign-in is shared and failed callbacks hide actions', async () => {
  let calls = 0
  const client = create({ signinRedirect: async () => calls++, signinRedirectCallback: async () => { throw Error() } })
  await Promise.all([client.signIn(), client.signIn()])
  assert.equal(calls, 1)
  await client.callback(issuer)
  assert.equal(client.getSession().status, 'callback-failed')
  assert.equal(permits(client.getPermissions('a'), gate), false)
})

test('pending, resource-specific all/any, mismatched response and denied access', async t => {
  const client = create()
  await client.callback(issuer)
  const fetch = t.mock.method(globalThis, 'fetch', async url => reply(url.hostname[0]))
  const query = client.refresh('a')
  assert.equal(client.getPermissions('a').status, 'pending')
  assert.equal(permits(client.getPermissions('a'), gate), false)
  await Promise.all([query, client.refresh('b')])
  assert.equal(permits(client.getPermissions('a'), gate), true)
  assert.equal(permits(client.getPermissions('b'), gate), false)
  assert.equal(permits(client.getPermissions('b'), { ...gate, mode: 'any' }), true)
  await assert.rejects(client.request('a', 'https://b.test/'))
  fetch.mock.mockImplementation(async () => reply('a'))
  await client.refresh('b')
  assert.equal(client.getPermissions('b').status, 'unavailable')
  fetch.mock.mockImplementation(async () => new Response(null, {status:403}))
  await client.request('a', 'edit')
  assert.equal(client.getPermissions('a').status, 'denied')
  assert.equal(permits(client.getPermissions('a'), gate), false)
})

test('logout and changed account invalidate in-flight permission responses', async t => {
  let subject = 'reader'
  const client = create({ signinRedirectCallback: async () => user(subject) })
  await client.callback(issuer)
  const late = Promise.withResolvers()
  t.mock.method(globalThis, 'fetch', () => late.promise)
  const query = client.refresh('a')
  await Promise.resolve()
  await client.signOut()
  assert.equal(client.getSession().status, 'signed-out')
  subject = 'other'
  await client.callback(issuer)
  late.resolve(reply('a'))
  await query
  assert.equal(client.getSession().subject, 'other')
  assert.equal(permits(client.getPermissions('a'), gate), false)
})

test('silent renewal cannot switch subjects or retain expired permissions', async () => {
  const client = create({ signinSilent: async () => user('other') })
  await client.callback(issuer)
  await assert.rejects(client.token('b'))
  assert.equal(client.getSession().status, 'expired')
  assert.equal(permits(client.getPermissions('a'), gate), false)
})

test('per-audience permission subscriptions ignore unrelated audience updates', async t => {
  const client = create()
  await client.callback(issuer)
  t.mock.method(globalThis, 'fetch', async url => reply(url.hostname[0]))
  let aEvents = 0
  let bEvents = 0
  const unsubA = client.subscribePermissions('a', () => aEvents++)
  const unsubB = client.subscribePermissions('b', () => bEvents++)
  await client.refresh('a')
  assert.ok(aEvents > 0)
  assert.equal(bEvents, 0)
  unsubA()
  unsubB()
})
