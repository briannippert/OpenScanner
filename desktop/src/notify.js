// Which desktop notifications to show. A channel is announced once per burst of calls, not once per call.
const { sameFrequency } = require('./frequency');

const QUIET_MS = 60000;

class Announcer {
  #last = new Map();

  constructor(now = Date.now) { this.now = now; }

  forCall(call, config) {
    if (!config.notifyChannels.some(f => sameFrequency(f, call.frequency))) return null;
    const previous = this.#last.get(call.frequency);
    const now = this.now();
    this.#last.set(call.frequency, now);
    if (previous !== undefined && now - previous < QUIET_MS) return null;
    return { title: call.name, body: 'Call on the air' };
  }

  forEvent(event, config) {
    if (!config.notifyTones) return null;
    const channel = event.alphaTag || `${event.frequency} MHz`;
    if (event.type === 'TONE_OUT') return { title: `Tone-out: ${event.label}`, body: channel };
    if (event.type === 'EMERGENCY') return { title: 'Radio emergency', body: [channel, event.unitId && `unit ${event.unitId}`].filter(Boolean).join(', ') };
    return null;
  }
}

module.exports = { Announcer, QUIET_MS };
