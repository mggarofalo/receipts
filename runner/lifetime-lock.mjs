import { openSync, writeFileSync, closeSync, unlinkSync, existsSync, readlinkSync, fstatSync, statSync } from 'node:fs';
import { hostname } from 'node:os';
import { join } from 'node:path';

// Never steal on age. An API may die while its provider child is still alive.
// aliveFd is the API's inherited share of the .node.alive kernel lock. Holding it for this
// process's whole life is what lets a later recovery prove this child gone on any host.
export function acquireLifetimeLock(home, permit, aliveFd) {
  const alive = inheritedAliveLock(home, aliveFd);
  const path = join(home, '.node.lock');
  let fd;
  try { fd = openSync(path, 'wx', 0o600); }
  catch { throw new Error('busy'); }
  try {
    const namespace = process.platform === 'linux' ? readlinkSync('/proc/self/ns/pid') : 'host';
    writeFileSync(fd, `${hostname()}|${namespace}|${process.pid}${alive ? '|alive' : ''}`);
    // Recovery removes old permits while holding this same lifetime guard.
    // A delayed orphan therefore cannot begin after recovery released the guard.
    if (!/^[a-f0-9]{32}$/.test(permit ?? '') || !existsSync(join(home, '.permit-' + permit))) throw new Error('busy');
  } catch {
    closeSync(fd); unlinkSync(path); throw new Error('busy');
  }
  return () => { closeSync(fd); unlinkSync(path); };
}

// Absent means a legacy launch (no kernel proof). Present but not that exact open file fails closed.
function inheritedAliveLock(home, aliveFd) {
  if (aliveFd === undefined) return false;
  try {
    if (!/^\d+$/.test(aliveFd)) throw new Error('busy');
    const held = fstatSync(Number(aliveFd));
    const lock = statSync(join(home, '.node.alive'));
    if (held.dev !== lock.dev || held.ino !== lock.ino) throw new Error('busy');
    return true;
  } catch { throw new Error('busy'); }
}
