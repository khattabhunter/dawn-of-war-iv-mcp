// Tests the production Node BridgeClient against the real C# named-pipe server.
import { BridgeClient } from '../server/dist/bridge.js';
const client = new BridgeClient({ discoveryPath: process.argv[2], timeoutMs: 3000 });
const result = await client.call('node.interop', { value: 42 });
if (result.method !== 'node.interop' || result.args?.value !== 42) {
  throw new Error('C# bridge response was not understood by the production Node client.');
}
const large = await client.call('payload', { size: 2 * 1024 * 1024 });
if (large.text?.length !== 2 * 1024 * 1024) {
  throw new Error('Large response was truncated between C# and Node.');
}
console.log('PASS Node-to-C# named-pipe interoperability');
