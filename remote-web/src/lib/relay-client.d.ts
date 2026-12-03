// Types for client/relay-client.js. Copy both files together and keep them in step.
export type RelayStatus = 'connecting' | 'connected' | 'reconnecting' | 'stopped'
export type RelayFatal = 'bad_request' | 'room_taken' | 'kicked' | 'room_closed'
export type RelayTarget = 'host' | 'members' | 'all' | string | string[]

export interface RelayMember {
  clientId: string
  name: string
  meta: unknown
  online: boolean
  lastSeen?: number
}

export interface RelayWelcome {
  role: 'host' | 'member'
  room: string
  clientId: string
  hostOnline: boolean
  options: { memberBroadcast: boolean }
  state: Record<string, unknown>
  members?: RelayMember[]
  memberState: Record<string, unknown>
  /** Server clock (ms) when the welcome was sent, for correcting device clock skew. */
  serverTime: number
}

export interface RelayMessage {
  from: string
  role: 'host' | 'member'
  type: string
  data: unknown
  id?: string
  ts: number
}

export interface RelayPresence {
  clientId: string
  name: string
  meta: unknown
  online: boolean
}

export interface RelaySendResult {
  ok: boolean
  error?: string
  id?: string
  delivered?: number
  duplicate?: boolean
}

export interface RelaySendOptions {
  reliable?: boolean
  waitAck?: boolean
  persist?: boolean
  id?: string
}

interface RelayEvents {
  status: (status: RelayStatus, detail?: string) => void
  welcome: (welcome: RelayWelcome) => void
  message: (message: RelayMessage) => void
  presence: (presence: RelayPresence) => void
  host: (host: { online: boolean }) => void
  state: (change: { scope: 'room' | 'member'; key: string; value: unknown; clientId?: string }) => void
  fatal: (code: RelayFatal) => void
  closed: (info: { reason: string }) => void
  outbox: (size: number) => void
}

export interface Relay {
  readonly clientId: string
  readonly status: RelayStatus
  readonly connected: boolean
  readonly pending: number
  on<E extends keyof RelayEvents>(event: E, fn: RelayEvents[E]): () => void
  send(to: RelayTarget, type: string, data: unknown, options?: RelaySendOptions): Promise<RelaySendResult>
  setState(scope: 'room' | 'member', key: string, value: unknown): Promise<RelaySendResult>
  updateProfile(next: { name?: string; meta?: unknown }): void
  kick(clientId: string): Promise<RelaySendResult>
  closeRoom(): Promise<RelaySendResult>
  close(): void
  reconnect(): void
}

export interface CreateRelayOptions {
  url: string
  app: string
  room: string
  role: 'host' | 'member'
  clientId: string
  hostKey?: string
  name?: string
  meta?: unknown
  options?: { memberBroadcast?: boolean }
  outboxKey?: string
}

export function createRelay(options: CreateRelayOptions): Relay
export function getOrCreateHostKey(storageKey: string): string
export function getOrCreateClientId(storageKey: string): string
export function relayUrlFor(location?: { hostname: string; origin: string }): string
