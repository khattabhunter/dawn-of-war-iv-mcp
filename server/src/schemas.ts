import { z } from 'zod';

export const emptyArguments = z.object({}).strict();
export const entityId = z.union([
  z.number().int().nonnegative().max(0xffff_ffff),
  z.string().min(1).max(80).regex(/^[A-Za-z0-9_.:-]+$/),
]);
export const listEntitiesArguments = z.object({
  owner: z.enum(['local', 'visible']).default('local'),
  limit: z.number().int().min(1).max(200).default(100),
}).strict();
export const eventsArguments = z.object({
  afterSequence: z.number().int().nonnegative().max(Number.MAX_SAFE_INTEGER).default(0),
  limit: z.number().int().min(1).max(100).default(50),
}).strict();
export const position = z.object({
  x: z.number().min(-1_000_000).max(1_000_000),
  y: z.number().min(-1_000_000).max(1_000_000),
}).strict();
const battleGeneration = z.number().int().nonnegative().max(Number.MAX_SAFE_INTEGER);
// New native observation/action APIs use the game's actual signed Int32 IDs.
export const nativeEntityId = z.number().int().nonnegative().max(0x7fff_ffff);
export const nativePosition = z.object({
  x: z.number().min(-100_000).max(100_000),
  y: z.number().min(-100_000).max(100_000),
}).strict();
export const inspectEntityArguments = z.object({
  entityId: nativeEntityId,
  expectedBattleGeneration: battleGeneration.optional(),
}).strict();
export const mapArguments = z.object({
  expectedBattleGeneration: battleGeneration.optional(),
}).strict();
export const observeArguments = z.object({
  owner: z.enum(['local', 'visible']).default('local'),
  limit: z.number().int().min(1).max(200).default(32),
  includeDetails: z.boolean().default(true),
  includeMap: z.boolean().default(true),
  expectedBattleGeneration: battleGeneration.optional(),
}).strict();
export const actionsArguments = z.object({
  entityId: nativeEntityId,
  limit: z.number().int().min(1).max(256).default(64),
  expectedBattleGeneration: battleGeneration.optional(),
}).strict();
export const performActionArguments = z.object({
  actionId: z.string().length(32).regex(/^[A-Fa-f0-9]{32}$/),
  expectedBattleGeneration: battleGeneration,
  position: nativePosition.optional(),
  targetId: nativeEntityId.optional(),
  direction: nativePosition.optional(),
}).strict();
export const orderArguments = z.object({
  kind: z.enum(['move', 'attack_move', 'attack', 'stop', 'retreat']),
  entityIds: z.array(entityId).min(1).max(64),
  position: position.optional(),
  targetId: entityId.optional(),
  expectedBattleGeneration: battleGeneration.optional(),
}).strict().superRefine((order, ctx) => {
  if (new Set(order.entityIds.map(String)).size !== order.entityIds.length) {
    ctx.addIssue({ code: 'custom', path: ['entityIds'], message: 'Entity IDs must be unique.' });
  }
  const needsPosition = order.kind === 'move' || order.kind === 'attack_move';
  if (needsPosition !== (order.position !== undefined)) {
    ctx.addIssue({ code: 'custom', path: ['position'], message: 'Position is required only for move and attack_move orders.' });
  }
  if ((order.kind === 'attack') !== (order.targetId !== undefined)) {
    ctx.addIssue({ code: 'custom', path: ['targetId'], message: 'Target ID is required only for attack orders.' });
  }
});
export const pauseArguments = z.object({ paused: z.boolean(), expectedBattleGeneration: battleGeneration.optional() }).strict();
export const stepArguments = z.object({ seconds: z.number().min(0.05).max(10), expectedBattleGeneration: battleGeneration.optional() }).strict();
export const capabilitiesSchema = z.object({
  methods: z.array(z.string().min(1).max(80)).max(64),
  supportedOrderKinds: z.array(z.string().min(1).max(32)).max(16).optional(),
}).passthrough();
export type Capabilities = z.infer<typeof capabilitiesSchema>;
