import { InMemoryWebStorage, UserManager, WebStorageStateStore, type User } from 'oidc-client-ts'

export type Resource = { audience: string; scope: string; api: string }
export type ClientOptions = {
  issuer: string
  clientId: string
  callback: string
  silentCallback: string
  signedOut: string
  sendResourceIndicator?: boolean
  resources: readonly Resource[]
}

export type Session = { status: 'signed-out' | 'signing-in' | 'callback-failed' | 'expired' }
  | { status: 'authenticated'; issuer: string; subject: string }
export type Permissions = { status: 'pending' | 'denied' | 'unavailable' | 'signed-out' }
  | { status: 'ready'; values: readonly string[] }
export type PermissionGate = { mode: 'all' | 'any'; permissions: readonly [string, ...string[]] }

const permissionSetCache = new WeakMap<readonly string[], Set<string>>()

function getPermissionSet(values: readonly string[]): Set<string> | null {
  if (!Object.isFrozen(values)) return null
  let set = permissionSetCache.get(values)
  if (!set) {
    set = new Set(values)
    permissionSetCache.set(values, set)
  }
  return set
}

export function permits(access: Permissions, gate: PermissionGate): boolean {
  if (access.status !== 'ready' || !gate.permissions.length) return false
  const cachedSet = getPermissionSet(access.values)
  if (cachedSet) {
    if (gate.mode === 'all') {
      for (let i = 0; i < gate.permissions.length; i++) {
        if (!cachedSet.has(gate.permissions[i])) return false
      }
      return true
    }
    if (gate.mode === 'any') {
      for (let i = 0; i < gate.permissions.length; i++) {
        if (cachedSet.has(gate.permissions[i])) return true
      }
    }
    return false
  }
  const granted = (name: string) => access.values.includes(name)
  return gate.mode === 'all' ? gate.permissions.every(granted) : gate.mode === 'any' && gate.permissions.some(granted)
}

type Manager = Pick<UserManager, 'signinRedirect' | 'signinSilent' | 'signinRedirectCallback' |
  'signinSilentCallback' | 'signoutRedirect' | 'removeUser'>
type Slot = {
  resource: Resource
  baseUrl: URL
  manager: Manager
  access: Permissions
  listeners: Set<() => void>
  user?: User
  renewal?: Promise<string>
  query?: Promise<void>
  timer?: ReturnType<typeof setTimeout>
  revision: number
}

function trusted(value: string) {
  const url = new URL(value)
  if (url.protocol !== 'https:' || url.username || url.password || url.search || url.hash)
    throw new Error('An HTTPS URL is required')
  return url
}

export class IdentityClient {
  private readonly slots = new Map<string, Slot>()
  private readonly primary: Slot
  private readonly listeners = new Set<() => void>()
  private session: Session = { status: 'signed-out' }
  private epoch = 0
  private login?: Promise<void>

  constructor(options: ClientOptions, managerFactory?: (resource: Resource) => Manager) {
    const issuer = trusted(options.issuer).href
    for (const uri of [options.callback, options.silentCallback, options.signedOut]) trusted(uri)
    for (const resource of options.resources) {
      if (!resource.audience || !resource.scope || /\s/.test(resource.scope) || this.slots.has(resource.audience))
        throw new Error('Invalid API configuration')
      const baseUrl = trusted(resource.api)
      if (!baseUrl.pathname.endsWith('/')) throw new Error('Invalid API configuration')
      const manager = managerFactory?.(resource) ?? new UserManager({
        authority: issuer,
        client_id: options.clientId,
        redirect_uri: options.callback,
        silent_redirect_uri: options.silentCallback,
        post_logout_redirect_uri: options.signedOut,
        response_type: 'code',
        disablePKCE: false,
        scope: 'openid ' + resource.scope,
        ...(options.sendResourceIndicator ? { resource: resource.audience, extraTokenParams: { resource: resource.audience } } : {}),
        automaticSilentRenew: false,
        loadUserInfo: false,
        userStore: new WebStorageStateStore({ store: new InMemoryWebStorage() }),
      })
      this.slots.set(resource.audience, {
        resource: { ...resource },
        baseUrl,
        manager,
        access: { status: 'signed-out' },
        listeners: new Set(),
        revision: 0,
      })
    }
    const primary = this.slots.values().next().value
    if (!primary) throw new Error('Configure at least one API')
    this.primary = primary
    this.issuer = issuer
  }
  readonly issuer: string

  subscribe = (listener: () => void) => {
    this.listeners.add(listener)
    return () => { this.listeners.delete(listener) }
  }
  subscribePermissions = (audience: string, listener: () => void) => {
    const slot = this.slot(audience)
    slot.listeners.add(listener)
    return () => { slot.listeners.delete(listener) }
  }
  getSession = () => this.session
  getPermissions = (audience: string) => this.slot(audience).access
  private emit(slot?: Slot) {
    for (const listener of this.listeners) listener()
    if (slot) {
      for (const listener of slot.listeners) listener()
    } else {
      for (const entry of this.slots.values()) {
        for (const listener of entry.listeners) listener()
      }
    }
  }
  private slot(audience: string) {
    const slot = this.slots.get(audience)
    if (!slot) throw new Error('Unknown resource')
    return slot
  }
  private reset(session: Session) {
    this.epoch++
    this.session = session
    this.login = undefined
    for (const slot of this.slots.values()) {
      clearTimeout(slot.timer)
      slot.user = undefined
      slot.renewal = undefined
      slot.query = undefined
      slot.revision++
      slot.access = { status: session.status === 'authenticated' ? 'pending' : 'signed-out' }
    }
    this.emit()
  }

  signIn = () => {
    if (this.login) return this.login
    this.reset({ status: 'signing-in' })
    const epoch = this.epoch
    this.login = this.primary.manager.signinRedirect().catch(() => {
      if (epoch === this.epoch) this.reset({ status: 'callback-failed' })
    })
    return this.login
  }

  async callback(url = location.href) {
    const epoch = this.epoch
    try {
      const user = await this.primary.manager.signinRedirectCallback(url)
      if (epoch !== this.epoch) return
      if (user.profile.iss !== this.issuer || !user.profile.sub) throw new Error('Invalid identity')
      if (user.expired) return this.reset({ status: 'expired' })
      this.reset({ status: 'authenticated', issuer: this.issuer, subject: user.profile.sub })
      this.remember(this.primary, user)
    } catch {
      if (epoch === this.epoch) this.reset({ status: 'callback-failed' })
    }
  }

  silentCallback = (url = location.href) => this.primary.manager.signinSilentCallback(url)

  signOut = async () => {
    const id_token_hint = this.primary.user?.id_token
    this.reset({ status: 'signed-out' })
    await Promise.all([...this.slots.values()].map(slot => slot.manager.removeUser()))
    await this.primary.manager.signoutRedirect({ id_token_hint })
  }

  private remember(slot: Slot, user: User) {
    slot.user = user
    clearTimeout(slot.timer)
    if (user.expires_in !== undefined) {
      slot.timer = setTimeout(() => {
        if (slot.user !== user) return
        slot.user = undefined
        void this.refresh(slot.resource.audience)
      }, Math.max(1000, (user.expires_in - 15) * 1000))
    }
  }

  token = async (audience: string): Promise<string> => {
    const slot = this.slot(audience)
    const session = this.session
    if (session.status !== 'authenticated') throw new Error('Sign-in required')
    if (slot.user && !slot.user.expired) return slot.user.access_token
    const epoch = this.epoch
    slot.renewal ??= slot.manager.signinSilent().then(user => {
      if (epoch !== this.epoch || !user || user.expired || user.profile.sub !== session.subject || user.profile.iss !== session.issuer)
        throw new Error('Session changed')
      this.remember(slot, user)
      return user.access_token
    }).catch(() => {
      if (epoch === this.epoch) this.reset({ status: 'expired' })
      throw new Error('Sign-in required')
    }).finally(() => { if (epoch === this.epoch) slot.renewal = undefined })
    return slot.renewal
  }

  async request(audience: string, path: string, init?: RequestInit): Promise<Response> {
    const slot = this.slot(audience)
    const base = slot.baseUrl
    const url = new URL(path, base)
    if (url.origin !== base.origin || !url.pathname.startsWith(base.pathname) || url.username || url.password)
      throw new Error('Request outside configured API')
    const epoch = this.epoch
    const headers = new Headers(init?.headers)
    headers.set('Authorization', 'Bearer ' + await this.token(audience))
    if (epoch !== this.epoch) throw new Error('Session changed')
    const response = await fetch(url, { ...init, headers, credentials: 'omit', redirect: 'error', cache: 'no-store' })
    if (epoch !== this.epoch) throw new Error('Session changed')
    if (response.status === 401 || response.status === 403) {
      slot.revision++
      slot.access = { status: 'denied' }
      if (response.status === 401) slot.user = undefined
      this.emit(slot)
    }
    return response
  }

  refresh = async (audience: string) => {
    const slot = this.slot(audience)
    if (this.session.status !== 'authenticated' || slot.query) return slot.query
    const revision = ++slot.revision
    const subject = this.session.subject
    slot.access = { status: 'pending' }
    this.emit(slot)
    const query = this.request(audience, 'me/permissions').then(async response => {
      if (!response.ok) throw new Error('Request failed')
      const body = await response.json()
      if (slot.revision !== revision) return
      if (body.resource !== audience || body.issuer !== this.issuer || body.subject !== subject || body.actor !== 'user'
        || !Array.isArray(body.permissions) || !body.permissions.every((p: unknown) => typeof p === 'string'))
        throw new Error('Mismatched permission response')
      slot.access = { status: 'ready', values: Object.freeze(body.permissions) }
    }).catch(() => {
      if (slot.revision === revision) slot.access = { status: 'unavailable' }
    }).finally(() => {
      if (slot.query === query) slot.query = undefined
      this.emit(slot)
    })
    slot.query = query
    return query
  }
}
