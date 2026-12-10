// 원본: ssamflow-relay/client/relay-client.d.ts 94d1cab (수정하지 말고 원본과 같이 유지)
// Types for client/relay-client.js. Copy both files together and keep them in step.
export type RelayStatus = 'connecting' | 'connected' | 'reconnecting' | 'stopped'
export type RelayFatal = 'bad_request' | 'room_taken' | 'kicked' | 'room_closed' | 'id_taken'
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
  /** What this relay supports, e.g. 'ackFanout', 'memberKey', 'fallback'. */
  features?: string[]
  /** Which relay sent it: 'primary' (Oracle), 'fallback' (gateway Durable Object) or 'both' (dual teacher, merged). */
  backend?: 'primary' | 'fallback' | 'both'
  /** The fallback relay woke from hibernation and lost its memory: upload your copies again (as after a restart). */
  rehydrated?: boolean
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
  /** (교사) 이미 접속한 clientId가 다른 주소에서 또 들어왔다. */
  duplicate?: boolean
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
  /** The relay in use changed (members and non-dual teachers). */
  backend: (backend: 'primary' | 'fallback') => void
}

export interface Relay {
  readonly clientId: string
  readonly status: RelayStatus
  readonly connected: boolean
  readonly pending: number
  /** Relay in use now: 'primary', 'fallback', 'both' (dual teacher) or null when offline. */
  readonly backend: 'primary' | 'fallback' | 'both' | null
  /** Route to the primary relay: 'direct' (rt.ssamflow.com, Cloudflare proxy, no Worker), 'gateway' (app host /__relay) or 'given' (any other URL). */
  readonly route?: 'direct' | 'gateway' | 'given'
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
  /** 학생 기기 비밀값(선택, 16자 이상). getOrCreateMemberKey()로 만든다. */
  memberKey?: string
  name?: string
  meta?: unknown
  options?: { memberBroadcast?: boolean }
  outboxKey?: string
  /** Fallback relay URL. Default: <app origin>/__relay2 when url is <app origin>/__relay on *.ssamflow.com, otherwise none. null turns it off. */
  fallbackUrl?: string | null
  /** Teacher only: stay on both relays at once (default true when there is a fallback). */
  dual?: boolean
  /** Failover timing in ms (defaults: connectMs 5000, stableMs 8000, hostSeekMs 6000, settleMs 20000). */
  failover?: { connectMs?: number; stableMs?: number; hostSeekMs?: number; settleMs?: number }
}

export function createRelay(options: CreateRelayOptions): Relay
export function getOrCreateHostKey(storageKey: string): string
export function getOrCreateMemberKey(storageKey: string): string
export function getOrCreateClientId(storageKey: string): string
export function relayUrlFor(location?: { hostname: string; origin: string }): string
export function fallbackUrlFor(location?: { hostname: string; origin: string }): string | null

/** App-wide defaults. Call once at startup, before createRelay. fallback: false turns off the /__relay2 backup relay (direct rt and gateway only). */
export function setRelayDefaults(next?: { fallback?: boolean }): void
