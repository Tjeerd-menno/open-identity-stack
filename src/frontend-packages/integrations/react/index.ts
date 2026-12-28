import { createContext, createElement, useCallback, useContext, useEffect, useSyncExternalStore, type ReactNode } from 'react'
import { permits, type IdentityClient, type PermissionGate } from '@openidentitystack/client'

const Context = createContext<IdentityClient | null>(null)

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
  const read = () => client.getPermissions(audience)
  const access = useSyncExternalStore(client.subscribe, read, read)
  useEffect(() => {
    if (session.status !== 'authenticated') return
    const update = () => { void client.refresh(audience) }
    update()
    window.addEventListener('focus', update)
    return () => window.removeEventListener('focus', update)
  }, [client, audience, session])
  return access
}

export function PermissionGateView({ audience, gate, children }: { audience: string; gate: PermissionGate; children: ReactNode }) {
  return permits(usePermissions(audience), gate) ? children : null
}
