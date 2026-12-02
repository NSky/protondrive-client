#!/usr/bin/env node
// Starts the protondrive program from the platform package npm installed next to this one (an optionalDependency
// that matches this machine's os, cpu and libc), passing on the arguments, the standard streams and the exit code.
'use strict';

const { spawn } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const { name, version } = require('../package.json');

const platforms = {
  'linux x64': 'linux-x64',
  'linux arm64': 'linux-arm64',
  'win32 x64': 'win-x64',
  'win32 arm64': 'win-arm64',
  'darwin x64': 'osx-x64',
  'darwin arm64': 'osx-arm64',
};

function fail(message) {
  process.stderr.write(`protondrive: ${message}\n`);
  process.exit(1);
}

const rid = platforms[`${process.platform} ${process.arch}`];
if (!rid) {
  fail(`there is no build for ${process.platform} on ${process.arch}. Builds exist for Linux (glibc), Windows and macOS, on x64 and arm64.`);
}

if (process.platform === 'linux') {
  const report = process.report && process.report.getReport();
  const header = report && (typeof report === 'string' ? JSON.parse(report) : report).header;
  if (header && !header.glibcVersionRuntime) {
    fail('this Linux uses musl (Alpine?), but protondrive is built for glibc 2.34 or newer.');
  }
}

const platformPackage = `${name}-${rid}`;
let program;
try {
  const folder = path.dirname(require.resolve(`${platformPackage}/package.json`));
  program = path.join(folder, rid.startsWith('win-') ? 'protondrive.exe' : 'protondrive');
} catch {
  fail(`the package ${platformPackage}@${version} is not installed. npm installs it along with ${name} unless ` +
    `optional dependencies are left out (--omit=optional): reinstall ${name} without that option.`);
}

// npm keeps the executable bit of packed files, but an unpacked copy (a cache, a zip) may have lost it.
if (process.platform !== 'win32') {
  try {
    fs.accessSync(program, fs.constants.X_OK);
  } catch {
    try {
      fs.chmodSync(program, 0o755);
    } catch {
      // Spawning reports the problem.
    }
  }
}

const child = spawn(program, process.argv.slice(2), { stdio: 'inherit' });

// Ctrl+C in a terminal reaches protondrive directly (same process group), which stops cleanly and exits with 130:
// this process only waits for that. A signal sent to this process alone, such as an MCP client stopping its server,
// is passed on.
process.on('SIGINT', () => {});
for (const signal of ['SIGTERM', 'SIGHUP']) {
  process.on(signal, () => child.kill(signal));
}

child.on('error', (error) => fail(`could not start ${program}: ${error.message}`));
child.on('exit', (code, signal) => {
  if (signal) {
    process.removeAllListeners(signal);
    process.kill(process.pid, signal);
    return;
  }
  process.exit(code ?? 1);
});
