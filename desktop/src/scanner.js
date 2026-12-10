// The app's own connection to the scanner server: live state for the tray and mini player, and the commands they send.
const { EventEmitter } = require('node:events');
const WebSocket = require('ws');

const RECONNECT_MS = 2000;

const callOn = channel => ({ frequency: channel.frequency, name: channel.alphaTag || `${channel.frequency} MHz` });

/** What is being received now: [{ frequency, name }]. There can be several, on a wideband SDR or on two receivers. */
function activeCalls(state) {
  const calls = (state?.parallelChannels ?? []).filter(c => c.isActive)
    .map(c => callOn(c.channel));
  if (calls.length > 0) return calls;
  if (!state?.isAudioStreaming && state?.status !== 'RECEIVING') return [];
  return state.currentChannel ? [callOn(state.currentChannel)] : [];
}

/** One line for the tray and the mini player. */
function describe(state) {
  if (!state) return 'Starting';
  const calls = activeCalls(state);
  if (calls.length > 0) return calls.map(c => c.name).join(', ');
  if (!state.isHardwareConnected) return 'No radio connected';
  if (state.manualHoldFrequency != null) return `Holding ${state.currentChannel?.alphaTag ?? `${state.manualHoldFrequency} MHz`}`;
  if (state.status !== 'IDLE') return 'Scanning';
  const sdrs = (state.devices ?? []).filter(d => d.enabled && d.role !== 'Radio');
  return sdrs.length > 0 && sdrs.every(d => d.role === 'Idle') ? 'No channels' : 'Stopped';
}

/** Whether the DM-1701 itself is connected. With an SDR beside it, the scanner is connected when either is. */
function radioConnected(state) {
  return !!(state?.devices?.find(d => d.role === 'Radio') ?? state)?.isHardwareConnected;
}

/** Emits 'state' (state), 'call' ({frequency, name}) when one starts, 'event' (fire tone-out and so on). */
class Scanner extends EventEmitter {
  state = null;
  receiver = { isSdr: true, zones: [], zone: null };
  #active = new Set();

  connect(url) {
    this.close();
    this.url = url;
    const ws = new WebSocket(`${url.replace('http', 'ws')}/ws/control`);
    this.ws = ws;
    ws.on('message', data => {
      try { this.#onMessage(JSON.parse(data)); } catch { /* not one of ours */ }
    });
    ws.on('error', () => {});
    ws.on('close', () => {
      if (this.ws === ws) this.timer = setTimeout(() => this.connect(url), RECONNECT_MS);
    });
  }

  close() {
    clearTimeout(this.timer);
    const { ws } = this;
    this.ws = null;
    ws?.terminate();
  }

  #onMessage({ type, payload }) {
    if (type === 'STATE_UPDATE') {
      const wasConnected = this.state && radioConnected(this.state);
      this.state = payload;
      const calls = activeCalls(payload);
      for (const call of calls) if (!this.#active.has(call.frequency)) this.emit('call', call);
      this.#active = new Set(calls.map(c => c.frequency));
      if (radioConnected(payload) !== wasConnected) void this.refreshReceiver();
      this.emit('state', payload);
    } else if (type === 'NEW_EVENT') {
      this.emit('event', payload);
    }
  }

  async api(method, path, body) {
    const response = await fetch(`${this.url}/api/${path}`, {
      method,
      headers: body ? { 'Content-Type': 'application/json' } : undefined,
      body: body && JSON.stringify(body),
      signal: AbortSignal.timeout(15000),
    });
    if (!response.ok) throw new Error(`${method} ${path}: ${response.status}`);
    return response.headers.get('content-type')?.includes('json') ? response.json() : null;
  }

  async refreshReceiver() {
    try {
      this.receiver = await this.api('GET', 'receiver');
      this.emit('state', this.state);
    } catch { /* asked again on the next change */ }
  }

  async setZone(zone) {
    this.receiver = await this.api('PUT', 'receiver/zone', { zone });
    this.emit('state', this.state);
  }

  /** The frequency Hold and Skip act on. */
  target() {
    return activeCalls(this.state)[0]?.frequency ?? this.state?.currentFrequency ?? null;
  }

  toggleHold() {
    if (this.state?.manualHoldFrequency != null) return this.api('DELETE', 'scanner/hold');
    const frequency = this.target();
    return frequency == null ? Promise.resolve() : this.api('PUT', 'scanner/hold', { frequency });
  }

  skip() {
    const call = activeCalls(this.state)[0];
    return call ? this.api('POST', 'scanner/avoids', { frequency: call.frequency, duration: 10 }) : Promise.resolve();
  }
}

module.exports = { Scanner, activeCalls, describe, radioConnected };
