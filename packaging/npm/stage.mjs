#!/usr/bin/env node
// Lays out the npm packages in a folder, ready for "npm pack" (the Makefile's "npm" target runs both):
//
//   node packaging/npm/stage.mjs platform <name> <version> <rid> <program-folder> <out-folder>
//     <name>-<rid>: the program and its two native libraries from <program-folder> (what "make" or "make portable"
//     built), limited to that os, cpu and libc.
//   node packaging/npm/stage.mjs main <name> <version> <out-folder>
//     <name>: the "protondrive" command (protondrive.js), with the six platform packages as optionalDependencies, so
//     npm installs only the one for the machine.
//
// <name> is the npm package name, such as @nskylabs/protondrive-cli.
import { chmodSync, copyFileSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const root = join(here, '..', '..');

const platforms = {
  'linux-x64': { os: 'linux', cpu: 'x64', libc: 'glibc', label: 'Linux x64 (glibc)' },
  'linux-arm64': { os: 'linux', cpu: 'arm64', libc: 'glibc', label: 'Linux arm64 (glibc)' },
  'win-x64': { os: 'win32', cpu: 'x64', label: 'Windows x64' },
  'win-arm64': { os: 'win32', cpu: 'arm64', label: 'Windows arm64' },
  'osx-x64': { os: 'darwin', cpu: 'x64', label: 'macOS x64' },
  'osx-arm64': { os: 'darwin', cpu: 'arm64', label: 'macOS arm64' },
};

const common = {
  license: 'MIT',
  author: 'nSky Labs',
  homepage: 'https://github.com/NSky/protondrive-client#readme',
  repository: { type: 'git', url: 'git+https://github.com/NSky/protondrive-client.git' },
  bugs: { url: 'https://github.com/NSky/protondrive-client/issues' },
  publishConfig: { access: 'public' },
};

function fail(message) {
  console.error(`stage.mjs: ${message}`);
  process.exit(1);
}

function folderFor(name, out) {
  const folder = join(out, name.replace(/^@/, '').replace('/', '-'));
  rmSync(folder, { recursive: true, force: true });
  mkdirSync(folder, { recursive: true });
  return folder;
}

function writeJson(folder, value) {
  writeFileSync(join(folder, 'package.json'), `${JSON.stringify(value, null, 2)}\n`);
}

function stagePlatform(name, version, rid, programFolder, out) {
  const platform = platforms[rid] ?? fail(`unknown RID ${rid}`);
  const program = rid.startsWith('win-') ? 'protondrive.exe' : 'protondrive';
  const files = readdirSync(programFolder).filter((file) => file === program || /\.(so|dylib|dll)$/.test(file));
  if (!files.includes(program)) {
    fail(`${join(programFolder, program)} does not exist`);
  }

  const folder = folderFor(`${name}-${rid}`, out);
  for (const file of files) {
    copyFileSync(join(programFolder, file), join(folder, file));
  }
  if (!rid.startsWith('win-')) {
    chmodSync(join(folder, program), 0o755);
  }
  copyFileSync(join(root, 'LICENSE'), join(folder, 'LICENSE'));
  writeFileSync(join(folder, 'README.md'),
    `# ${name}-${rid}\n\nThe protondrive program for ${platform.label}. Install [${name}](https://www.npmjs.com/package/${name}) ` +
    'instead: it installs this package on matching machines and provides the `protondrive` command.\n');

  writeJson(folder, {
    name: `${name}-${rid}`,
    version,
    description: `The protondrive program for ${platform.label}, installed by ${name}`,
    ...common,
    os: [platform.os],
    cpu: [platform.cpu],
    ...(platform.libc ? { libc: [platform.libc] } : {}),
    preferUnplugged: true,
  });
  return folder;
}

function stageMain(name, version, out) {
  const folder = folderFor(name, out);
  mkdirSync(join(folder, 'bin'));
  copyFileSync(join(here, 'protondrive.js'), join(folder, 'bin', 'protondrive.js'));
  chmodSync(join(folder, 'bin', 'protondrive.js'), 0o755);
  copyFileSync(join(here, 'README.md'), join(folder, 'README.md'));
  copyFileSync(join(root, 'LICENSE'), join(folder, 'LICENSE'));

  // The MCP Registry checks that this package names the server it lists (server.json at the repository root).
  const mcpName = JSON.parse(readFileSync(join(root, 'server.json'), 'utf8')).name;

  writeJson(folder, {
    name,
    version,
    mcpName,
    description: 'Unofficial Proton Drive command-line client: file commands, two-way folder sync and an MCP server',
    keywords: ['proton', 'proton-drive', 'cli', 'sync', 'mcp', 'mcp-server', 'end-to-end-encryption'],
    ...common,
    bin: { protondrive: 'bin/protondrive.js' },
    files: ['bin', 'README.md', 'LICENSE'],
    engines: { node: '>=18' },
    optionalDependencies: Object.fromEntries(Object.keys(platforms).map((rid) => [`${name}-${rid}`, version])),
  });
  return folder;
}

const [command, ...args] = process.argv.slice(2);
let folder;
if (command === 'platform' && args.length === 5) {
  folder = stagePlatform(...args);
} else if (command === 'main' && args.length === 3) {
  folder = stageMain(...args);
} else {
  fail('usage: stage.mjs platform <name> <version> <rid> <program-folder> <out-folder> | main <name> <version> <out-folder>');
}
console.log(folder);
