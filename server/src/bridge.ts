import { randomUUID } from 'node:crypto';
import { open } from 'node:fs/promises';
import { createConnection } from 'node:net';
import path from 'node:path';
import type { Duplex } from 'node:stream';
import { TextDecoder } from 'node:util';
import { z } from 'zod';

export const MAX_DISCOVERY_BYTES = 8192;
export const MAX_REQUEST_BYTES = 64 * 1024;
export const MAX_RESPONSE_BYTES = 4 * 1024 * 1024;
export const DEFAULT_TIMEOUT_MS = 15_000;

const discoverySchema = z.object({
  protocolVersion: z.literal(1),
  processId: z.number().int().positive().max(0xffff_ffff),
  pipeName: z.string().regex(/^\\\\\.\\pipe\\dow4-mcp-[A-Za-z0-9._-]{1,128}$/),
  token: z.string().min(32).max(256).regex(/^[A-Za-z0-9+/_=-]+$/),
  startedAt: z.iso.datetime({ offset: true }),
});

const responseSchema = z.discriminatedUnion('ok', [
  z.object({ version: z.literal(1), id: z.string().min(1).max(128), ok: z.literal(true), result: z.unknown() }).strict(),
  z.object({
    version: z.literal(1), id: z.string().min(1).max(128), ok: z.literal(false),
    error: z.object({ code: z.string().min(1).max(80), message: z.string().max(4096) }).strict(),
  }).strict(),
]);

export type BridgeDiscovery = z.infer<typeof discoverySchema>;
export type JsonObject = Record<string, unknown>;
export type BridgeErrorCode =
  | 'BRIDGE_NOT_FOUND' | 'BRIDGE_DISCOVERY_INVALID' | 'BRIDGE_UNAVAILABLE' | 'BRIDGE_ACCESS_DENIED'
  | 'BRIDGE_TIMEOUT' | 'BRIDGE_PROTOCOL_ERROR' | 'BRIDGE_RESPONSE_TOO_LARGE'
  | 'REQUEST_TOO_LARGE' | 'CANCELLED' | 'UNSUPPORTED_METHOD' | 'BRIDGE_REJECTED';

export class BridgeError extends Error {
  constructor(readonly code: BridgeErrorCode, message: string, readonly bridgeCode?: string) {
    super(message);
    this.name = 'BridgeError';
  }
}

export interface BridgeTransport {
  call(method: string, params?: JsonObject, signal?: AbortSignal): Promise<unknown>;
}

interface BridgeClientOptions {
  discoveryPath?: string;
  timeoutMs?: number;
  /** Test seam only. Production callers use Node's local named-pipe transport. */
  connect?: (pipeName: string) => Duplex;
  readDiscovery?: (filePath: string) => Promise<Uint8Array>;
}

export function defaultDiscoveryPath(environment: NodeJS.ProcessEnv = process.env): string {
  if (environment.DOW4_MCP_BRIDGE_FILE) return environment.DOW4_MCP_BRIDGE_FILE;
  if (!environment.LOCALAPPDATA) {
    throw new BridgeError('BRIDGE_NOT_FOUND', 'LOCALAPPDATA is unavailable. Run on Windows or set DOW4_MCP_BRIDGE_FILE to the local bridge discovery file.');
  }
  return path.join(environment.LOCALAPPDATA, 'DoW4Mcp', 'bridge.json');
}

async function readSmallFile(filePath: string): Promise<Uint8Array> {
  const file = await open(filePath, 'r');
  try {
    const stat = await file.stat();
    if (!stat.isFile() || stat.size > MAX_DISCOVERY_BYTES) {
      throw new BridgeError('BRIDGE_DISCOVERY_INVALID', 'The bridge discovery file must be a regular file no larger than 8 KiB.');
    }
    // A bounded read also handles a file that grows between stat() and read().
    const buffer = Buffer.alloc(MAX_DISCOVERY_BYTES + 1);
    const { bytesRead } = await file.read(buffer, 0, buffer.length, 0);
    return buffer.subarray(0, bytesRead);
  } finally {
    await file.close();
  }
}

function decodeJson(bytes: Uint8Array): unknown {
  return JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
}

function connectionError(error: unknown, fallbackMessage: string): BridgeError {
  // Inspect only the stable OS code. Raw socket errors contain the pipe path
  // and must never be forwarded to a tool result or CLI output.
  const code = typeof error === 'object' && error !== null && 'code' in error ? error.code : undefined;
  if (code === 'EPERM' || code === 'EACCES') {
    return new BridgeError('BRIDGE_ACCESS_DENIED', 'Windows denied access to the local game bridge. Run the game and MCP client under the same Windows account and elevation level; prefer starting the game normally without administrator rights. After relaunching, check status. Inspect fresh game state before retrying any previously dispatched order.');
  }
  return new BridgeError('BRIDGE_UNAVAILABLE', fallbackMessage);
}

export function parseDiscovery(bytes: Uint8Array): BridgeDiscovery {
  if (bytes.byteLength > MAX_DISCOVERY_BYTES) {
    throw new BridgeError('BRIDGE_DISCOVERY_INVALID', 'The bridge discovery file exceeds 8 KiB.');
  }
  try {
    return discoverySchema.parse(decodeJson(bytes));
  } catch {
    // Never include raw discovery data or validation errors: they contain the token.
    throw new BridgeError('BRIDGE_DISCOVERY_INVALID', 'The bridge discovery file is invalid or names a non-local pipe. Start the supported game bridge again.');
  }
}

export class BridgeClient implements BridgeTransport {
  private readonly discoveryPath: string | undefined;
  private readonly timeoutMs: number;
  private readonly connect: (pipeName: string) => Duplex;
  private readonly readDiscovery: (filePath: string) => Promise<Uint8Array>;
  private requestTail = Promise.resolve();
  private pendingCalls = 0;

  constructor(options: BridgeClientOptions = {}) {
    this.discoveryPath = options.discoveryPath;
    this.timeoutMs = options.timeoutMs ?? DEFAULT_TIMEOUT_MS;
    if (!Number.isInteger(this.timeoutMs) || this.timeoutMs < 20 || this.timeoutMs > 30_000) {
      throw new Error('Bridge timeout must be an integer from 20 to 30000 ms.');
    }
    this.connect = options.connect ?? ((pipeName) => createConnection(pipeName));
    this.readDiscovery = options.readDiscovery ?? readSmallFile;
  }

  async call(method: string, params: JsonObject = {}, signal?: AbortSignal): Promise<unknown> {
    if (signal?.aborted) throw new BridgeError('CANCELLED', 'The request was cancelled before dispatch.');
    if (this.pendingCalls >= 16) throw new BridgeError('BRIDGE_UNAVAILABLE', 'Too many bridge requests are queued. Wait for existing calls before retrying.');
    this.pendingCalls++;
    const previous = this.requestTail;
    let release!: () => void;
    this.requestTail = new Promise<void>((resolve) => { release = resolve; });
    await previous;
    try { return await this.performCall(method, params, signal); }
    finally { this.pendingCalls--; release(); }
  }

  private async performCall(method: string, params: JsonObject, signal?: AbortSignal): Promise<unknown> {
    if (signal?.aborted) throw new BridgeError('CANCELLED', 'The request was cancelled before dispatch.');
    let bytes: Uint8Array;
    try {
      bytes = await this.readDiscovery(this.discoveryPath ?? defaultDiscoveryPath());
    } catch (error) {
      if (error instanceof BridgeError) throw error;
      throw new BridgeError('BRIDGE_NOT_FOUND', 'The Dawn of War IV bridge is not running or its discovery file cannot be read. Start the game with the bridge installed.');
    }
    const discovery = parseDiscovery(bytes);
    const id = randomUUID();
    const request = Buffer.from(JSON.stringify({ version: 1, id, token: discovery.token, method, params }) + '\n', 'utf8');
    if (request.byteLength > MAX_REQUEST_BYTES) throw new BridgeError('REQUEST_TOO_LARGE', 'The request exceeds the 64 KiB bridge limit.');
    if (signal?.aborted) throw new BridgeError('CANCELLED', 'The request was cancelled before dispatch.');

    return new Promise((resolve, reject) => {
      let settled = false;
      let socket: Duplex | undefined;
      let length = 0;
      const chunks: Buffer[] = [];
      const finish = (error?: BridgeError, result?: unknown): void => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        signal?.removeEventListener('abort', cancelled);
        socket?.destroy();
        if (error) reject(error); else resolve(result);
      };
      const cancelled = (): void => finish(new BridgeError('CANCELLED', 'The request was cancelled. A dispatched game order may already have taken effect; inspect fresh game state before retrying.'));
      const timer = setTimeout(() => finish(new BridgeError('BRIDGE_TIMEOUT', 'The game bridge did not respond in time. A dispatched game order may already have taken effect; inspect fresh game state before retrying.')), this.timeoutMs);
      signal?.addEventListener('abort', cancelled, { once: true });
      if (signal?.aborted) { cancelled(); return; }
      try {
        socket = this.connect(discovery.pipeName);
      } catch (error) {
        finish(connectionError(error, 'Could not connect to the local game bridge. Start the game again and retry status.'));
        return;
      }
      socket.once('connect', () => { if (!settled) socket?.write(request); });
      socket.on('error', (error: unknown) => finish(connectionError(error, 'The local game bridge connection failed. Inspect fresh game state before retrying any order.')));
      socket.on('end', () => finish(new BridgeError('BRIDGE_PROTOCOL_ERROR', 'The game bridge closed the connection without a complete response.')));
      socket.on('close', () => finish(new BridgeError('BRIDGE_UNAVAILABLE', 'The game bridge connection closed before a response was received.')));
      socket.on('data', (input: Buffer | string) => {
        if (settled) return;
        const chunk = Buffer.isBuffer(input) ? input : Buffer.from(input);
        length += chunk.length;
        if (length > MAX_RESPONSE_BYTES) {
          finish(new BridgeError('BRIDGE_RESPONSE_TOO_LARGE', 'The bridge response exceeds 4 MiB. Request fewer entities or events.'));
          return;
        }
        chunks.push(chunk);
        if (!chunk.includes(0x0a)) return;
        const all = Buffer.concat(chunks, length);
        const newline = all.indexOf(0x0a);
        // Exactly one response per connection. Extra records are a protocol error.
        if (all.subarray(newline + 1).some((byte) => ![0x09, 0x0a, 0x0d, 0x20].includes(byte))) {
          finish(new BridgeError('BRIDGE_PROTOCOL_ERROR', 'The game bridge sent multiple response records.'));
          return;
        }
        try {
          const response = responseSchema.parse(decodeJson(all.subarray(0, newline)));
          if (response.id !== id) throw new Error('Mismatched response ID.');
          if (!response.ok) {
            const cleanMessage = response.error.message.split(discovery.token).join('[redacted]');
            const cleanCode = response.error.code.split(discovery.token).join('[redacted]');
            finish(new BridgeError('BRIDGE_REJECTED', cleanMessage, cleanCode));
          } else {
            if (response.result === undefined) throw new Error('Missing result.');
            // A bridge must not accidentally leak its session credential in tool output.
            const encoded = JSON.stringify(response.result);
            if (encoded.includes(discovery.token)) throw new Error('Credential in response.');
            finish(undefined, response.result);
          }
        } catch {
          finish(new BridgeError('BRIDGE_PROTOCOL_ERROR', 'The game bridge returned invalid JSON, a mismatched response ID, or an invalid protocol message.'));
        }
      });
    });
  }
}
