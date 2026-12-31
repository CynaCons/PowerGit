#!/usr/bin/env node
// Connects an MCP client (stdio) to the running PowerGit app. It does what
// `powergit mcp` does (frontend/src-tauri/src/mcp_shim.rs), without needing to
// know where the app is installed. Keep the endpoint rules the same as there.
import { connect } from 'node:net';
import { homedir } from 'node:os';
import { join } from 'node:path';

function endpoint({ USERNAME = '', POWERGIT_MCP_ENDPOINT, POWERGIT_DATA_DIR, XDG_DATA_HOME }) {
  if (POWERGIT_MCP_ENDPOINT) return POWERGIT_MCP_ENDPOINT;
  if (process.platform === 'win32') {
    const user = USERNAME.replace(/[A-Z]/g, (c) => c.toLowerCase()).replace(/[^a-z0-9_-]/gu, '_');
    return `\\\\.\\pipe\\PowerGit.mcp.${user}`;
  }
  const base =
    POWERGIT_DATA_DIR ||
    (XDG_DATA_HOME ? join(XDG_DATA_HOME, 'PowerGit') : join(homedir(), '.local/share/PowerGit'));
  return join(base, 'mcp.sock');
}

// The engine can be between two connections for a moment: try for a second.
const deadline = Date.now() + 1000;
function open() {
  const socket = connect(endpoint(process.env));
  socket.once('connect', () => {
    socket.removeAllListeners('error');
    socket.on('error', () => process.exit(0));
    process.stdin.pipe(socket);
    socket.pipe(process.stdout);
    socket.on('close', () => process.exit(0));
  });
  socket.once('error', () => {
    if (Date.now() < deadline) {
      setTimeout(open, 40);
      return;
    }
    console.error('PowerGit is not running — start it, then retry');
    process.exit(2);
  });
}
open();
