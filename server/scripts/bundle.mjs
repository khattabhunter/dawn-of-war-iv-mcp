import { build } from 'esbuild';
import { createHash } from 'node:crypto';
import { readFile, readdir, mkdir, writeFile, stat } from 'node:fs/promises';
import { builtinModules } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const out = path.join(root, 'bundle');
const packageInfo = JSON.parse(await readFile(path.join(root, 'package.json'), 'utf8'));
await mkdir(out, { recursive: true });
const built = await build({
  absWorkingDir: root,
  entryPoints: ['src/index.ts'],
  outfile: 'bundle/dow4-mcp.cjs',
  platform: 'node',
  target: 'node20.19',
  format: 'cjs',
  bundle: true,
  minify: false,
  sourcemap: false,
  legalComments: 'eof',
  metafile: true,
  logLevel: 'warning',
});
const nodeBuiltins = new Set(builtinModules.flatMap(name => [name, `node:${name}`]));
for (const output of Object.values(built.metafile.outputs)) {
  for (const dependency of output.imports) {
    if (dependency.external && !nodeBuiltins.has(dependency.path)) {
      throw new Error(`Bundle still requires an external package: ${dependency.path}`);
    }
  }
}

async function owningPackage(input) {
  let directory = path.dirname(path.resolve(root, input));
  const boundary = path.join(root, 'node_modules');
  while (directory.startsWith(boundary + path.sep)) {
    try {
      const info = JSON.parse(await readFile(path.join(directory, 'package.json'), 'utf8'));
      if (info.name && info.version) return { directory, info };
    } catch (error) { if (error.code !== 'ENOENT') throw error; }
    directory = path.dirname(directory);
  }
  throw new Error(`Could not identify the license owner of bundled input ${input}`);
}

const includedPackages = new Map();
for (const input of Object.keys(built.metafile.inputs)) {
  if (!input.replaceAll('\\', '/').includes('node_modules/')) continue;
  const owner = await owningPackage(input);
  includedPackages.set(`${owner.info.name}@${owner.info.version}`, owner);
}
const notices = [
  'Dawn of War IV MCP server — bundled third-party notices',
  `Server version: ${packageInfo.version}`,
  'This file accompanies dow4-mcp.cjs. Preserve it when redistributing the bundle.',
  'Only packages whose code is included by the bundler are listed below.',
  '',
];
const dependencies = [];
for (const [name, { directory, info }] of [...includedPackages].sort(([a], [b]) => a.localeCompare(b))) {
  const licenseFiles = (await readdir(directory)).filter(file => /^(licen[cs]e|copying|notice)([.-]|$)/i.test(file)).sort();
  if (!licenseFiles.length) throw new Error(`No license/notice file found for ${name}; do not redistribute an incomplete notice bundle.`);
  dependencies.push({ name: info.name, version: info.version, license: info.license ?? 'SEE NOTICE', noticeFiles: licenseFiles });
  notices.push('='.repeat(78), `${name} — ${info.license ?? 'SEE NOTICE'}`, '');
  for (const file of licenseFiles) {
    const filePath = path.join(directory, file);
    const fileInfo = await stat(filePath);
    if (!fileInfo.isFile() || fileInfo.size > 512 * 1024) throw new Error(`Unexpected license file: ${name}/${file}`);
    notices.push(`--- ${file} ---`, (await readFile(filePath, 'utf8')).trimEnd(), '');
  }
}
const noticesPath = path.join(out, 'THIRD_PARTY_NOTICES.txt');
await writeFile(noticesPath, notices.join('\n') + '\n', 'utf8');
const hashFile = async file => createHash('sha256').update(await readFile(file)).digest('hex');
const manifest = {
  name: packageInfo.name,
  version: packageInfo.version,
  node: packageInfo.engines.node,
  format: 'commonjs',
  dependencies,
  files: {
    'dow4-mcp.cjs': await hashFile(path.join(out, 'dow4-mcp.cjs')),
    'THIRD_PARTY_NOTICES.txt': await hashFile(noticesPath),
  },
};
await writeFile(path.join(out, 'bundle-manifest.json'), JSON.stringify(manifest, null, 2) + '\n', 'utf8');
process.stdout.write(`Built bundle/dow4-mcp.cjs (${dependencies.length} bundled dependency notices).\n`);
