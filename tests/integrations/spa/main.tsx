import { createRoot } from 'react-dom/client'
import { useState } from 'react'
import { IdentityClient, permits } from '@openidentitystack/client'
import { IdentityProvider, useIdentity, usePermissions, useSession } from '@openidentitystack/react'

const resources = ['orders', 'reports'].map((scope, index) => ({
  audience: 'urn:sample:' + scope, scope, api: 'https://localhost:' + (7441 + index) + '/',
}))
const client = new IdentityClient({
  issuer: 'https://localhost:7440/', clientId: 'sample-spa',
  callback: location.origin + '/callback', silentCallback: location.origin + '/silent',
  signedOut: location.origin + '/', resources,
})

function Panel({ scope, audience }: typeof resources[number]) {
  const identity = useIdentity()
  const access = usePermissions(audience)
  const [result, setResult] = useState('')
  const read = scope + ':item:read'
  const edit = scope + ':item:edit'
  async function call(path: string) {
    const response = await identity.request(audience, path)
    setResult(path + ' ' + response.status)
  }
  return <article id={scope}>
    <h2>{scope}</h2><small>{audience}</small>
    <p>{access.status}</p>
    {permits(access, { mode: 'all', permissions: [read] }) && <button onClick={() => call('read')}>Read</button>}
    {permits(access, { mode: 'all', permissions: [read, edit] }) && <button onClick={() => call('edit')}>Edit</button>}
    <button onClick={() => identity.refresh(audience)}>Refresh access</button>
    <output>{result}</output>
  </article>
}

function App() {
  const session = useSession()
  return <>
    <small>OpenIdentityStack / Delegated access</small>
    <h1>Resource permissions</h1>
    {session.status === 'authenticated'
      ? <><button onClick={client.signOut}>Sign out</button>
          <main>{resources.map(resource => <Panel key={resource.scope} {...resource} />)}</main></>
      : <><p>{session.status}</p><button onClick={client.signIn}>Sign in</button></>}
  </>
}

if (location.pathname === '/silent') {
  await client.silentCallback()
} else {
  if (location.pathname === '/callback') {
    await client.callback()
    history.replaceState(null, '', '/')
  }
  createRoot(document.getElementById('root')!).render(<IdentityProvider client={client}><App /></IdentityProvider>)
}
