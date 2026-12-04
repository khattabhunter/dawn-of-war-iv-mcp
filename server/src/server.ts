import { McpServer, type RegisteredTool } from '@modelcontextprotocol/sdk/server/mcp.js';
import type { CallToolResult, ToolAnnotations } from '@modelcontextprotocol/sdk/types.js';
import { z } from 'zod';
import { BridgeError, type BridgeTransport, type JsonObject } from './bridge.js';
import {
  actionsArguments, capabilitiesSchema, emptyArguments, eventsArguments,
  inspectEntityArguments, listEntitiesArguments, mapArguments, observeArguments,
  orderArguments, pauseArguments, performActionArguments, stepArguments, type Capabilities,
} from './schemas.js';

export const VERSION = '0.2.0-alpha.1';

const readOnly: ToolAnnotations = {
  readOnlyHint: true, destructiveHint: false, idempotentHint: true, openWorldHint: false,
};
const mutation: ToolAnnotations = {
  readOnlyHint: false, destructiveHint: true, idempotentHint: false, openWorldHint: false,
};

function result(data: unknown): CallToolResult {
  const structuredContent = typeof data === 'object' && data !== null && !Array.isArray(data)
    ? data as Record<string, unknown> : { result: data };
  return { content: [{ type: 'text', text: JSON.stringify(data) }], structuredContent };
}

function safeError(error: unknown): { code: string; message: string; bridgeCode?: string } {
  if (error instanceof BridgeError) {
    return {
      code: error.code, message: error.message,
      ...(error.bridgeCode === undefined ? {} : { bridgeCode: error.bridgeCode }),
    };
  }
  // Raw library exceptions can contain request data. Do not forward them.
  return { code: 'INTERNAL_ERROR', message: 'The MCP server could not complete this request. No automatic retry was performed.' };
}

function toolError(error: unknown): CallToolResult {
  return { ...result({ error: safeError(error) }), isError: true };
}

export interface GameServer {
  server: McpServer;
  refreshCapabilities(signal?: AbortSignal): Promise<Capabilities>;
}

/** Creates a stdio-compatible MCP service. The bridge transport is injected in tests. */
export function createGameServer(bridge: BridgeTransport): GameServer {
  const server = new McpServer({ name: 'dow4-mcp', version: VERSION }, {
    instructions: 'Dawn of War IV offline game integration. Call dow4_get_capabilities first; it discovers supported live tools. Only use IDs and positions from fresh game observations. Game orders may take effect before a timeout or cancellation: inspect state before retrying. Missing methods are not implemented or not validated. This server never simulates successful gameplay.',
    maxToolInputElements: 512,
  });
  const dynamic = new Map<string, RegisteredTool>();
  let methods = new Set<string>();
  let mutationTail = Promise.resolve();
  let queuedMutations = 0;

  const synchronize = (next: Set<string>): void => {
    methods = next;
    for (const [method, tool] of dynamic) {
      const enabled = next.has(method);
      if (enabled && !tool.enabled) tool.enable();
      else if (!enabled && tool.enabled) tool.disable();
    }
  };

  const refreshCapabilities = async (signal?: AbortSignal): Promise<Capabilities> => {
    try {
      const value = await bridge.call('bridge.capabilities', {}, signal);
      const parsed = capabilitiesSchema.safeParse(value);
      if (!parsed.success) throw new BridgeError('BRIDGE_PROTOCOL_ERROR', 'The game bridge returned an invalid capability list.');
      synchronize(new Set(parsed.data.methods));
      return parsed.data;
    } catch (error) {
      synchronize(new Set());
      throw error;
    }
  };

  const execute = async (method: string, params: JsonObject, signal: AbortSignal): Promise<unknown> => {
    // Revalidate at dispatch time: a menu transition or new game process can revoke capabilities.
    const capabilities = await refreshCapabilities(signal);
    if (!methods.has(method)) throw new BridgeError('UNSUPPORTED_METHOD', 'This action is not supported by the current game bridge state. Read capabilities for details.');
    if (method === 'game.order' && capabilities.supportedOrderKinds && !capabilities.supportedOrderKinds.includes(String(params.kind))) {
      throw new BridgeError('UNSUPPORTED_METHOD', 'This order kind is not supported by the current game bridge. Read supportedOrderKinds from capabilities.');
    }
    return bridge.call(method, params, signal);
  };

  const executeMutation = async (method: string, params: JsonObject, signal: AbortSignal): Promise<unknown> => {
    if (queuedMutations >= 8) throw new BridgeError('BRIDGE_UNAVAILABLE', 'Too many game orders are queued. Wait for existing requests and inspect state before issuing more.');
    queuedMutations++;
    const previous = mutationTail;
    let release!: () => void;
    mutationTail = new Promise<void>((resolve) => { release = resolve; });
    await previous;
    try {
      if (signal.aborted) throw new BridgeError('CANCELLED', 'The request was cancelled before dispatch.');
      const acknowledgement = await execute(method, params, signal);
      // Never turn successful dispatch into a blanket error if the follow-up read fails.
      if (!methods.has('game.state')) return { result: acknowledgement, state: null, stateError: { code: 'UNSUPPORTED_METHOD', message: 'Fresh game state is not available from this bridge.' } };
      try {
        const state = await bridge.call('game.state', {}, signal);
        return { result: acknowledgement, state };
      } catch (error) {
        return { result: acknowledgement, state: null, stateError: safeError(error) };
      }
    } finally {
      queuedMutations--;
      release();
    }
  };

  const register = (
    name: string, method: string, description: string, schema: z.ZodType<Record<string, unknown>>, mutates = false,
  ): void => {
    const tool = server.registerTool(name, {
      description, inputSchema: schema, annotations: mutates ? mutation : readOnly,
    }, async (params, extra) => {
      try {
        return result(await (mutates ? executeMutation : execute)(method, params as JsonObject, extra.signal));
      } catch (error) { return toolError(error); }
    });
    tool.disable();
    dynamic.set(method, tool);
  };

  server.registerTool('dow4_status', {
    description: 'Read the real local bridge status. This works independently of game adapter readiness. No game changes.',
    inputSchema: emptyArguments, annotations: readOnly,
  }, async (_params, extra) => {
    try { return result(await bridge.call('bridge.status', {}, extra.signal)); }
    catch (error) { synchronize(new Set()); return toolError(error); }
  });
  server.registerTool('dow4_get_capabilities', {
    description: 'Discover which game functions are implemented and currently supported. Refreshes the MCP tool list; unsupported gameplay tools remain hidden.',
    inputSchema: emptyArguments, annotations: readOnly,
  }, async (_params, extra) => {
    try { return result(await refreshCapabilities(extra.signal)); }
    catch (error) { return toolError(error); }
  });
  register('dow4_get_state', 'game.state', 'Read a fresh structured game snapshot supplied by the bridge. Fields are game/build dependent; missing data is not inferred.', emptyArguments);
  register('dow4_list_entities', 'game.entities', 'List local or currently visible entities. Use returned stable IDs for later orders. Results are bounded; this does not reveal hidden enemy units.', listEntitiesArguments);
  register('dow4_inspect_entity', 'game.inspect_entity', 'Inspect one owned or currently visible entity from a fresh snapshot. Returns only native fields available to the local player; unknown metrics remain null with unavailableFields. Preserve the bridge-provided tick, battleGeneration and provenance when recording observations.', inspectEntityArguments);
  register('dow4_get_map', 'game.map', 'Read native map bounds and available locations for the current offline battle. Geometry and unavailable fields are reported by the bridge; this does not reveal hidden enemy entities. Use native 2D coordinates from this response without a world-Z conversion.', mapArguments);
  register('dow4_observe', 'game.observe', 'Read state and at most 200 local or visible entities in one main-thread observation, optionally including entity details and map data. Defaults to 32 local entities with details and map. Keep the native provenance, tick, battleGeneration, truncation indicators and unavailableFields; missing values must not be inferred.', observeArguments);
  register('dow4_get_actions', 'game.actions', 'Discover at most 256 current native action options for one owned entity. Handles bind that entity and expire after 30 seconds. Read available, blockedReasons and targetType; do not invent identifiers or assume an unavailable option can execute. Query again after expiry or a battle transition.', actionsArguments);
  register('dow4_perform_action', 'game.perform_action', 'Request one native action using the exact actionId and battleGeneration from a fresh dow4_get_actions response. The handle binds its observed entity; do not supply entity IDs or guess native option identifiers. Supply position, targetId and direction only as required by the discovered targetType. The bridge revalidates native availability and targeting before dispatch. This can spend resources or affect combat. Returns the actual acknowledgement and fresh state when available, not proof of completion. Never automatically retry after timeout or cancellation.', performActionArguments, true);
  register('dow4_get_events', 'game.events', 'Read the bounded bridge-command journal after a sequence number. This is not a complete combat-event feed. Respect dropped-event indications.', eventsArguments);
  register('dow4_issue_order', 'game.order', 'Issue one normal offline game order to up to 64 local entities. Move/attack_move require native 2D map position {x,y}, copied from an entity.position or map snapshot; do not use worldPosition or guess a world-Z conversion. Attack requires targetId. Stop/retreat require neither. Returns bridge acknowledgement and a fresh state when available; acknowledgement does not imply the unit has finished its movement or attack. Never automatically retry on timeout.', orderArguments, true);
  register('dow4_set_paused', 'game.pause', 'Set the offline game simulation pause state using the available game adapter. Returns bridge confirmation and a fresh state. Available only when advertised by the bridge.', pauseArguments, true);
  register('dow4_step', 'game.step', 'Advance a paused offline simulation for 0.05–10 seconds through the available game adapter, then pause again. Changes game state and can trigger combat; it is not a preview. Never automatically retry on timeout.', stepArguments, true);

  return { server, refreshCapabilities };
}
