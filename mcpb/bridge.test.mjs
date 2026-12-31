// node --test mcpb/bridge.test.mjs
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtempSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const bridge = fileURLToPath(new URL('./bridge.mjs', import.meta.url));
const start = (dir) =>
  spawn(process.execPath, [bridge], {
    env: { ...process.env, POWERGIT_MCP_ENDPOINT: '', POWERGIT_DATA_DIR: dir },
  });
const skip = process.platform === 'win32' && 'uses a unix socket';

test('carries bytes both ways and ends when the app closes', { skip }, async () => {
  const dir = mkdtempSync(join(tmpdir(), 'pg-bridge-'));
  const app = createServer((socket) => socket.on('data', (data) => socket.end(`echo ${data}`)));
  app.listen(join(dir, 'mcp.sock'));
  await once(app, 'listening');
  const child = start(dir);
  child.stdin.write('hello\n');
  const [out] = await once(child.stdout, 'data');
  assert.equal(String(out), 'echo hello\n');
  const [code] = await once(child, 'exit');
  assert.equal(code, 0);
  app.close();
});

test('says so when PowerGit is not running', { skip }, async () => {
  const child = start(mkdtempSync(join(tmpdir(), 'pg-bridge-')));
  const [message] = await once(child.stderr, 'data');
  assert.match(String(message), /PowerGit is not running/);
  const [code] = await once(child, 'exit');
  assert.equal(code, 2);
});
