import { createContext, createElement, useCallback, useContext, useEffect, useSyncExternalStore, type ReactNode } from 'react'
import { permits, type IdentityClient, type PermissionGate } from '@openidentitystack/client'

const Context = createContext<IdentityClient | null>(null)

type FocusSubscription = { count: number; listener: () => void }
const focusSubscriptions = new WeakMap<IdentityClient, Map<string, FocusSubscription>>()

function subscribeFocusRefresh(client: IdentityClient, audience: string) {
  let byAudience = focusSubscriptions.get(client)
  if (!byAudience) {
    byAudience = new Map()
    focusSubscriptions.set(client, byAudience)
  }
  let entry = byAudience.get(audience)
  if (!entry) {
    const listener = () => { void client.refresh(audience) }
    entry = { count: 0, listener }
    byAudience.set(audience, entry)
    window.addEventListener('focus', listener)
  }
  entry.count++

  return () => {
    entry.count--
    if (entry.count === 0) {
      window.removeEventListener('focus', entry.listener)
      byAudience.delete(audience)
    }
  }
}

export function IdentityProvider({ client, children }: { client: IdentityClient; children: ReactNode }) {
  return createElement(Context.Provider, { value: client }, children)
}

export function useIdentity() {
  const client = useContext(Context)
  if (!client) throw new Error('IdentityProvider is missing')
  return client
}

export function useSession() {
  const client = useIdentity()
  return useSyncExternalStore(client.subscribe, client.getSession, client.getSession)
}

export function useAccessToken(audience: string) {
  const client = useIdentity()
  return useCallback(() => client.token(audience), [client, audience])
}

export function usePermissions(audience: string) {
  const client = useIdentity()
  const session = useSession()
  const subscribe = useCallback(
    (listener: () => void) => client.subscribePermissions(audience, listener),
    [client, audience]
  )
  const read = useCallback(() => client.getPermissions(audience), [client, audience])
  const access = useSyncExternalStore(subscribe, read, read)
  useEffect(() => {
    if (session.status !== 'authenticated') return
    if (client.getPermissions(audience).status !== 'ready') {
      void client.refresh(audience)
    }
    return subscribeFocusRefresh(client, audience)
  }, [client, audience, session])
  return access
}

export function PermissionGateView({ audience, gate, children }: { audience: string; gate: PermissionGate; children: ReactNode }) {
  return permits(usePermissions(audience), gate) ? children : null
}
