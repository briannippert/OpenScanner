/**
 * PCM ring-buffer player (AudioWorklet).
 *
 * The live scanner audio arrives as a stream of small frames over a WebSocket. Playing each
 * frame as its own AudioBufferSourceNode produces clicks at every frame boundary and gaps
 * whenever a frame is late. Instead, the main thread pushes Float32 samples into this
 * processor's per-channel ring buffer, and the audio thread pulls them at the hardware rate.
 *
 * Every discontinuity is smoothed:
 *   - Start / resume: playback waits for `primeSamples`, then fades in over FADE_SECONDS.
 *   - Running dry: the last FADE_SECONDS of what is buffered are faded out, so the end of a
 *     transmission (or a network stall) never stops on a non-zero sample. That stop was a click.
 *   - Too far behind: the excess is skipped with a short crossfade from the old read position
 *     to the new one. It used to be a hard jump, which also clicked.
 *
 * Messages from the main thread:
 *   { channels: Float32Array[] }  — append these deinterleaved samples
 *   { type: 'reset' }             — clear the buffer (e.g. context change)
 */
const FADE_SECONDS = 0.005;

class PcmPlayerProcessor extends AudioWorkletProcessor {
  constructor() {
    super();
    const sr = sampleRate; // AudioWorkletGlobalScope sample rate (e.g. 48000)
    this.capacity = Math.floor(sr * 6);              // hard safety ceiling
    this.channelData = [new Float32Array(this.capacity), new Float32Array(this.capacity)];
    this.readIndex = 0;
    this.writeIndex = 0;
    this.available = 0;          // samples per channel currently buffered
    this.started = false;        // becomes true once we've primed enough
    this.gain = 0;               // fade envelope, 0..1
    this.fadeSamples = Math.max(1, Math.floor(sr * FADE_SECONDS));
    this.fadeStep = 1 / this.fadeSamples;
    // The server now smooths its own output, so a short cushion is enough.
    this.primeSamples = Math.floor(sr * 0.1);
    this.targetLatency = Math.floor(sr * 0.15);
    this.maxLatency = Math.floor(sr * 0.5);
    this.skip = 0;               // samples to skip, by crossfade, at the next opportunity

    this.port.onmessage = (e) => {
      const data = e.data;
      if (data.type === 'reset') {
        this.readIndex = this.writeIndex = this.available = 0;
        this.started = false;
        this.gain = 0;
        this.skip = 0;
        return;
      }
      const channels = data.channels;
      if (!channels || channels.length === 0) return;
      const mono = channels.length === 1;
      const left = channels[0];
      const right = mono ? channels[0] : channels[1];
      const n = left.length;
      for (let i = 0; i < n; i++) {
        if (this.available >= this.capacity) {
          this.readIndex = (this.readIndex + 1) % this.capacity;
          this.available--;
        }
        this.channelData[0][this.writeIndex] = left[i];
        this.channelData[1][this.writeIndex] = right[i];
        this.writeIndex = (this.writeIndex + 1) % this.capacity;
        this.available++;
      }
      // Bound latency: if we've buffered far more than the target, schedule a skip back to it.
      if (this.available > this.maxLatency) {
        this.skip = this.available - this.targetLatency;
      }
    };
  }

  /** Sample `offset` past the read position, for channel `ch`. */
  at(ch, offset) {
    return this.channelData[ch][(this.readIndex + offset) % this.capacity];
  }

  process(_inputs, outputs) {
    const output = outputs[0];
    const frames = output[0].length;
    const outL = output[0];
    const outR = output.length > 1 ? output[1] : null;
    let i = 0;

    if (!this.started) {
      if (this.available >= this.primeSamples) {
        this.started = true;
        this.gain = 0;
      } else {
        outL.fill(0);
        if (outR) outR.fill(0);
        return true;
      }
    }

    // Skip the excess with a crossfade from where we are to where we should be.
    if (this.skip > 0 && this.available >= this.skip + this.fadeSamples) {
      const xf = Math.min(this.fadeSamples, frames);
      for (; i < xf; i++) {
        const t = (i + 1) / (xf + 1);
        outL[i] = (this.at(0, i) * (1 - t) + this.at(0, this.skip + i) * t) * this.gain;
        if (outR) outR[i] = (this.at(1, i) * (1 - t) + this.at(1, this.skip + i) * t) * this.gain;
      }
      this.readIndex = (this.readIndex + this.skip + xf) % this.capacity;
      this.available -= this.skip + xf;
      this.skip = 0;
    }

    for (; i < frames; i++) {
      if (this.available > 0) {
        // Fade in after a start; fade out over whatever is left once fewer than a fade's
        // worth of samples remain, so running dry lands on silence.
        const target = this.available > this.fadeSamples ? 1 : 0;
        if (target > this.gain) this.gain = Math.min(1, this.gain + this.fadeStep);
        else if (target < this.gain) this.gain = Math.max(0, this.gain - this.fadeStep);

        outL[i] = this.channelData[0][this.readIndex] * this.gain;
        if (outR) outR[i] = this.channelData[1][this.readIndex] * this.gain;
        this.readIndex = (this.readIndex + 1) % this.capacity;
        this.available--;
      } else {
        // Underrun: silence, and re-prime before resuming (avoids a stutter loop where we
        // start on a single sample and immediately drain).
        outL[i] = 0;
        if (outR) outR[i] = 0;
        this.started = false;
        this.gain = 0;
      }
    }
    return true;
  }
}

registerProcessor('pcm-player', PcmPlayerProcessor);
