import { useCallback, useEffect, useRef, useState } from 'react';
import {
  createOpusDecoder,
  detectAudioCodec,
  parseAudioFormat,
  type AudioFormat,
  type StreamDecoder,
} from '../audio/opusStream';

/** Packets to hold while an Opus decoder is being constructed (~500 ms at 20 ms/packet). */
const MAX_PENDING_PACKETS = 25;

export interface NowPlaying {
  id: string;
  filename: string;
  label?: string;
  duration: number;
  /** Normalized waveform peaks (0..1) for the scrubber. */
  peaks: number[];
}

/** Downsample an AudioBuffer to `buckets` normalized peak amplitudes. */
function computePeaks(buffer: AudioBuffer, buckets = 400): number[] {
  const data = buffer.getChannelData(0);
  const block = Math.max(1, Math.floor(data.length / buckets));
  const peaks: number[] = [];
  let max = 0;
  for (let i = 0; i < buckets; i++) {
    let peak = 0;
    const start = i * block;
    for (let j = 0; j < block && start + j < data.length; j++) {
      const v = Math.abs(data[start + j]);
      if (v > peak) peak = v;
    }
    peaks.push(peak);
    if (peak > max) max = peak;
  }
  return max > 0 ? peaks.map(p => p / max) : peaks;
}

/** How long the volume stays at zero before the live stream is dropped, so dragging past zero doesn't reconnect. */
export const MUTED_GRACE_MS = 5000;

/**
 * Owns the Web Audio pipeline: the shared AudioContext, gain/filter/analyser
 * graph, live PCM streaming over the audio WebSocket, and recorded-clip
 * playback with a seekable transport (position, pause, rate) for the Now Playing bar.
 *
 * @param volume 0..1, driven by the header slider. Gain is smoothed toward it. At zero the live stream is
 *   disconnected after a moment to save bandwidth, and comes back as soon as the volume does.
 * @param options.live Stream live scanner audio (default true). The map page turns this
 *   off until the user asks for it, so it only plays recorded clips.
 * @param options.onEnded Called when a recording finishes (true) or can't be loaded (false). Returns whether it started
 *   another, in which case the player stays on screen.
 * @param options.solo Receive only this channel (see `soloKey`); null for the full mix.
 */
export function useAudioPipeline(volume: number, options: { live?: boolean; solo?: string | null; onEnded?: (ok: boolean) => boolean } = {}) {
  const live = options.live ?? true;
  const solo = options.solo ?? null;
  const muted = volume === 0;
  const [mutedLong, setMutedLong] = useState(muted);
  if (!muted && mutedLong) setMutedLong(false);
  useEffect(() => {
    if (!muted) return;
    const timer = setTimeout(() => setMutedLong(true), MUTED_GRACE_MS);
    return () => clearTimeout(timer);
  }, [muted]);
  const streaming = live && !mutedLong;
  const [isAudioInitialized, setIsAudioInitialized] = useState(false);
  const [audioAnalyser, setAudioAnalyser] = useState<AnalyserNode | undefined>(undefined);
  const [nowPlaying, setNowPlaying] = useState<NowPlaying | null>(null);
  const [isPaused, setIsPaused] = useState(false);
  const [playbackRate, setPlaybackRateState] = useState(1);

  const wsAudio = useRef<WebSocket | null>(null);
  const soloRef = useRef(solo);
  const audioAnalyserRef = useRef<AnalyserNode | null>(null);
  const gainNodeRef = useRef<GainNode | null>(null);
  const filterNodeRef = useRef<BiquadFilterNode | null>(null);
  // Live-stream ring-buffer player (AudioWorklet) — replaces per-frame source
  // scheduling where supported. AudioWorklet requires a secure context, so on the
  // Pi over plain http:// it's unavailable and we fall back to scheduled buffer
  // sources (see nextStartTime below).
  const workletNodeRef = useRef<AudioWorkletNode | null>(null);
  const workletCtxRef = useRef<BaseAudioContext | null>(null);
  const workletSetupRef = useRef<Promise<AudioWorkletNode | null> | null>(null);
  const nextStartTime = useRef<number>(0); // fallback scheduler cursor
  const isPageHiddenRef = useRef(false);
  const volumeRef = useRef(volume);
  const onEndedRef = useRef(options.onEnded);
  useEffect(() => { onEndedRef.current = options.onEnded; });

  // Live-stream format, from the server's AUDIO_FORMAT frame on the audio socket itself. This
  // used to be inferred from parallelChannels on the *control* socket, which had no ordering
  // relationship to the samples — so a scan-mode switch could deinterleave stereo as mono.
  const formatRef = useRef<AudioFormat | null>(null);
  const decoderRef = useRef<StreamDecoder | null>(null);
  const pendingPacketsRef = useRef<ArrayBuffer[]>([]);
  /** Sticky once a decoder fails at runtime: reconnect asks for uncompressed PCM instead. */
  const forcePcmRef = useRef(false);

  // Playback transport state.
  const sourceRef = useRef<AudioBufferSourceNode | null>(null);
  const bufferRef = useRef<AudioBuffer | null>(null);
  const startedAtRef = useRef(0);   // ctx.currentTime when the current source started
  const offsetRef = useRef(0);      // buffer offset (sec) the current source started from
  const rateRef = useRef(1);
  const nowPlayingRef = useRef<NowPlaying | null>(null);
  // The clip being fetched and decoded, before it starts playing.
  // `paused`: pause was pressed meanwhile, so it waits instead of starting.
  const loadingRef = useRef<{ id: string; abort: AbortController; paused: boolean } | null>(null);
  const durationRef = useRef(0);

  useEffect(() => {
    volumeRef.current = volume;
    if (gainNodeRef.current) {
      gainNodeRef.current.gain.setTargetAtTime(volume, window.audioCtx?.currentTime || 0, 0.05);
    }
    localStorage.setItem('scannerVolume', volume.toString());
  }, [volume]);

  useEffect(() => { nowPlayingRef.current = nowPlaying; }, [nowPlaying]);

  /**
   * Hands decoded samples to the player: the ring-buffer worklet where available, otherwise
   * scheduled buffer sources. Both the PCM and Opus paths funnel through here, so they share one
   * analyser → filter → gain graph and the VU meter and spectrogram keep working unchanged.
   */
  const pushSamples = useCallback((left: Float32Array<ArrayBuffer>, right: Float32Array<ArrayBuffer>) => {
    const ctx = window.audioCtx;
    const analyser = audioAnalyserRef.current;
    if (!ctx || !analyser) return;

    const node = workletNodeRef.current;
    if (node) {
      // Preferred path: hand off to the ring-buffer worklet (contiguous
      // playback, no per-frame boundary pops), transferring the buffers.
      if (left === right) {
        node.port.postMessage({ channels: [left] }, [left.buffer]);
      } else {
        node.port.postMessage({ channels: [left, right] }, [left.buffer, right.buffer]);
      }
      return;
    }

    // Fallback (no AudioWorklet, e.g. http://): schedule a buffer source
    // into the analyser with a jitter buffer.
    const currentTime = ctx.currentTime;
    const JITTER_BUFFER = 0.2;
    const MAX_DRIFT = 0.6;
    // Already scheduled further ahead than we are willing to lag (a burst, e.g. the pre-roll
    // replayed when a listener joins mid-stream). Drop the chunk: moving the cursor back
    // instead would schedule it on top of audio that is still queued, and the two play at once.
    if (nextStartTime.current > currentTime + MAX_DRIFT) return;
    if (nextStartTime.current < currentTime) nextStartTime.current = currentTime + JITTER_BUFFER;

    const frames = left.length;
    const stereo = left !== right;
    // Buffer rate is the source PCM rate (48000), not ctx.sampleRate:
    // this declares the samples' true rate so the engine resamples
    // correctly if the device context runs at a different rate.
    const audioBuffer = ctx.createBuffer(stereo ? 2 : 1, frames, 48000);
    audioBuffer.copyToChannel(left, 0);
    if (stereo) audioBuffer.copyToChannel(right, 1);

    const source = ctx.createBufferSource();
    source.buffer = audioBuffer;
    source.connect(analyser);

    source.start(nextStartTime.current);
    nextStartTime.current += audioBuffer.duration;
  }, []);

  const ensureCtx = useCallback(async (): Promise<AudioContext | null> => {
    let ctx = window.audioCtx;
    if (!ctx) {
      const AudioContextClass = window.AudioContext || window.webkitAudioContext;
      if (!AudioContextClass) return null;
      ctx = new AudioContextClass({ sampleRate: 48000 });
      window.audioCtx = ctx;
    }
    if (ctx.state === 'suspended') await ctx.resume();
    if (!gainNodeRef.current || gainNodeRef.current.context !== ctx) {
      const gainNode = ctx.createGain();
      gainNode.gain.value = volumeRef.current;
      gainNode.connect(ctx.destination);
      gainNodeRef.current = gainNode;
    }
    return ctx;
  }, []);

  // Build (once per context) the live-stream graph: [worklet] → analyser → filter
  // → gain. Returns the worklet node, or null when AudioWorklet is unavailable
  // (non-secure context, e.g. the Pi over http://) — callers then fall back to
  // scheduling buffer sources into the same analyser.
  const ensureLiveGraph = useCallback(async (ctx: AudioContext): Promise<AudioWorkletNode | null> => {
    // Callers wait for the one setup: returning early while the worklet module was still
    // loading handed back a null node, so the first frames took the fallback path and played
    // over (and out of order with) the frames that waited for the worklet.
    if (!workletSetupRef.current || workletCtxRef.current !== ctx) {
      workletCtxRef.current = ctx;
      workletSetupRef.current = (async () => {
        if (!gainNodeRef.current || gainNodeRef.current.context !== ctx) {
          const gainNode = ctx.createGain();
          gainNode.gain.value = volumeRef.current;
          gainNode.connect(ctx.destination);
          gainNodeRef.current = gainNode;
        }
        const filter = ctx.createBiquadFilter();
        filter.type = 'lowpass';
        filter.frequency.value = 3400; // voice band; less muffled than the old 2 kHz
        filter.connect(gainNodeRef.current);
        filterNodeRef.current = filter;

        const analyser = ctx.createAnalyser();
        analyser.fftSize = 1024;
        analyser.connect(filter);

        // AudioWorklet is only available in a secure context. When it isn't, leave
        // the node null and let the caller use the buffer-source fallback.
        let node: AudioWorkletNode | null = null;
        if (ctx.audioWorklet) {
          try {
            await ctx.audioWorklet.addModule('/pcm-player-processor.js');
            node = new AudioWorkletNode(ctx, 'pcm-player', { outputChannelCount: [2] });
            node.connect(analyser);
          } catch (err) {
            if (!(err instanceof Error) || !/already|registered/i.test(err.message)) {
              console.error('[Audio] Worklet unavailable, using buffer-source fallback:', err);
            }
            node = null;
          }
        }
        // Published together once the worklet is settled, so pushSamples never sees the
        // analyser without knowing which path to use.
        workletNodeRef.current = node;
        audioAnalyserRef.current = analyser;
        setAudioAnalyser(analyser);
        return node;
      })();
    }
    return workletSetupRef.current;
  }, []);

  const initAudio = useCallback(async () => {
    const ctx = await ensureCtx();
    if (ctx) await ensureLiveGraph(ctx);
    setIsAudioInitialized(true);
  }, [ensureCtx, ensureLiveGraph]);

  useEffect(() => {
    window.addEventListener('click', initAudio);
    window.addEventListener('touchstart', initAudio);
    return () => {
      window.removeEventListener('click', initAudio);
      window.removeEventListener('touchstart', initAudio);
    };
  }, [initAudio]);

  useEffect(() => {
    const onVisibilityChange = () => {
      isPageHiddenRef.current = document.visibilityState === 'hidden';
      // Clear any stale buffered audio so we resume live, not behind. Packets were dropped while
      // hidden, so the Opus decoder needs its prediction state cleared too.
      if (document.visibilityState === 'visible') {
        workletNodeRef.current?.port.postMessage({ type: 'reset' });
        decoderRef.current?.reset();
      }
    };
    document.addEventListener('visibilitychange', onVisibilityChange);
    return () => document.removeEventListener('visibilitychange', onVisibilityChange);
  }, []);

  const currentPosition = useCallback((ctx: AudioContext) =>
    offsetRef.current + (ctx.currentTime - startedAtRef.current) * rateRef.current, []);

  // Stop the current source. Its onended uses an identity check, so replacing
  // sourceRef (here → null, or in startFrom → the new source) makes any stale
  // onended a no-op — this is what makes rapid scrubbing safe.
  const stopSource = useCallback(() => {
    if (sourceRef.current) {
      const s = sourceRef.current;
      sourceRef.current = null;
      try { s.stop(); } catch { /* already stopped */ }
    }
  }, []);

  const stop = useCallback(() => {
    loadingRef.current?.abort.abort();
    loadingRef.current = null;
    stopSource();
    bufferRef.current = null;
    offsetRef.current = 0;
    setNowPlaying(null);
    setIsPaused(false);
  }, [stopSource]);

  /**
   * Current playback position in seconds. Deliberately not React state: it changes every
   * frame, and holding it here would re-render the whole app at 60 fps while a clip plays.
   * The Now Playing bar polls this from its own animation frame loop instead.
   */
  const getPosition = useCallback(() => {
    const ctx = window.audioCtx;
    if (!ctx || !sourceRef.current) return offsetRef.current;
    return Math.max(0, Math.min(durationRef.current, currentPosition(ctx)));
  }, [currentPosition]);

  // Start a source playing from `offsetSec`.
  const startFrom = useCallback((offsetSec: number) => {
    const ctx = window.audioCtx;
    const buffer = bufferRef.current;
    if (!ctx || !buffer || !gainNodeRef.current) return;
    stopSource();
    const source = ctx.createBufferSource();
    source.buffer = buffer;
    source.playbackRate.value = rateRef.current;
    source.connect(gainNodeRef.current);
    source.onended = () => {
      // Only the source that is still current represents a natural end-of-clip;
      // a source we replaced (seek/pause/stop) is no longer current → ignore.
      if (sourceRef.current !== source) return;
      sourceRef.current = null;
      bufferRef.current = null;
      offsetRef.current = 0;
      setIsPaused(false);
      if (!onEndedRef.current?.(true)) setNowPlaying(null);
    };
    source.start(0, Math.max(0, offsetSec));
    sourceRef.current = source;
    startedAtRef.current = ctx.currentTime;
    offsetRef.current = offsetSec;
    setIsPaused(false);
  }, [stopSource]);

  /** Play (or toggle off) a recorded clip. `continuing` moves on to this clip: it never
   *  toggles off, and the player stays on screen while it loads. */
  const playRawAudio = useCallback(async (id: string, filename: string, duration?: number, label?: string, continuing = false) => {
    // Toggle: clicking the clip that is playing, or still loading, stops it.
    if (!continuing && (nowPlayingRef.current?.id === id || loadingRef.current?.id === id)) {
      stop();
      return;
    }
    if (continuing) {
      loadingRef.current?.abort.abort();
      stopSource();
      bufferRef.current = null;
      offsetRef.current = 0;
      setIsPaused(false);
    } else {
      stop();
    }

    // A newer click (or stop) supersedes this load: it aborts the fetch, and every step
    // below checks it is still the current load, so a slow clip can't replace a newer one.
    const load = { id, abort: new AbortController(), paused: false };
    loadingRef.current = load;
    const current = () => loadingRef.current === load;

    const ctx = await ensureCtx();
    if (!ctx || !current()) return;

    try {
      const response = await fetch(`/audio/${filename}`, { signal: load.abort.signal });
      if (!current()) return;
      if (!response.ok) {
        console.error(`Failed to load audio: ${response.status} ${response.statusText}`);
        stop();
        onEndedRef.current?.(false);
        return;
      }
      const arrayBuffer = await response.arrayBuffer();
      if (!current()) return;
      let buffer: AudioBuffer;

      if (filename.endsWith('.raw')) {
        const int16Array = new Int16Array(arrayBuffer);
        const float32Array = new Float32Array(int16Array.length);
        for (let i = 0; i < int16Array.length; i++) float32Array[i] = int16Array[i] / 32768;
        let sampleRate = 48000;
        if (duration && duration > 0) {
          const calculatedRate = int16Array.length / duration;
          if (Math.abs(calculatedRate - 8000) < Math.abs(calculatedRate - 48000)) sampleRate = 8000;
        }
        buffer = ctx.createBuffer(1, float32Array.length, sampleRate);
        buffer.copyToChannel(float32Array, 0);
      } else {
        buffer = await ctx.decodeAudioData(arrayBuffer);
      }
      if (!current()) return;
      loadingRef.current = null;

      bufferRef.current = buffer;
      durationRef.current = buffer.duration;
      rateRef.current = playbackRate;
      setNowPlaying({ id, filename, label, duration: buffer.duration, peaks: computePeaks(buffer) });
      if (!load.paused) startFrom(0);
    } catch (e) {
      if (!current()) return; // aborted by a newer click
      console.error('Playback failed:', e);
      stop();
      onEndedRef.current?.(false);
    }
  }, [ensureCtx, stop, stopSource, startFrom, playbackRate]);

  const togglePause = useCallback(() => {
    const load = loadingRef.current;
    if (load) {
      load.paused = !load.paused;
      setIsPaused(load.paused);
      return;
    }
    const ctx = window.audioCtx;
    if (!ctx || !bufferRef.current) return;
    if (isPaused) {
      startFrom(offsetRef.current);
    } else {
      const pos = Math.min(durationRef.current, currentPosition(ctx));
      stopSource();
      offsetRef.current = pos;
      setIsPaused(true);
    }
  }, [isPaused, startFrom, stopSource, currentPosition]);

  const seek = useCallback((sec: number) => {
    if (!bufferRef.current) return;
    const target = Math.max(0, Math.min(durationRef.current, sec));
    if (isPaused) {
      offsetRef.current = target;
    } else {
      startFrom(target);
    }
  }, [isPaused, startFrom]);

  const setRate = useCallback((rate: number) => {
    setPlaybackRateState(rate);
    const ctx = window.audioCtx;
    if (ctx && sourceRef.current && !isPaused) {
      // Rebase bookkeeping so position stays continuous, then change speed live.
      const pos = Math.min(durationRef.current, currentPosition(ctx));
      offsetRef.current = pos;
      startedAtRef.current = ctx.currentTime;
      rateRef.current = rate;
      sourceRef.current.playbackRate.value = rate;
    } else {
      rateRef.current = rate;
    }
  }, [isPaused, currentPosition]);

  // Switch the live stream in place. Declared before the socket effect, which reads the ref on
  // connecting; a socket still connecting catches up in its onopen.
  useEffect(() => {
    if (soloRef.current === solo) return;
    soloRef.current = solo;
    if (wsAudio.current?.readyState === WebSocket.OPEN) wsAudio.current.send(JSON.stringify({ type: 'SOLO', channel: solo }));
    // Don't play out what is buffered from the old stream.
    workletNodeRef.current?.port.postMessage({ type: 'reset' });
    decoderRef.current?.reset();
    pendingPacketsRef.current = [];
  }, [solo]);

  // Live audio WebSocket. The server sends whichever codec we ask for: Opus (~24 kbps) where the
  // browser can decode it, raw Int16 PCM (768 kbps) otherwise.
  useEffect(() => {
    if (!streaming) return;
    const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsAudioBase = `${wsProtocol}//${window.location.host}/ws/audio`;
    let closed = false;
    let reconnectTimer: ReturnType<typeof setTimeout> | undefined;
    // Guards against a slow decoder construction resolving after the format moved on again.
    let decoderGeneration = 0;

    const closeDecoder = () => {
      decoderRef.current?.close();
      decoderRef.current = null;
      pendingPacketsRef.current = [];
    };

    const onDecoded = (channels: Float32Array<ArrayBuffer>[]) => {
      if (channels.length === 0) return;
      pushSamples(channels[0], channels.length > 1 ? channels[1] : channels[0]);
    };

    const onDecoderError = (err: unknown) => {
      console.error('[Audio] Opus decoding failed; falling back to PCM:', err);
      forcePcmRef.current = true;
      closeDecoder();
      wsAudio.current?.close(); // the reconnect below comes back asking for PCM
    };

    const applyFormat = (fmt: AudioFormat) => {
      const prev = formatRef.current;
      formatRef.current = fmt;
      if (prev && prev.codec === fmt.codec && prev.channels === fmt.channels) {
        // The same format announced again marks the start of another stream (solo changed), which
        // the decoder must not predict from the old one.
        decoderRef.current?.reset();
        pendingPacketsRef.current = [];
        return;
      }

      // Anything buffered describes the old format.
      workletNodeRef.current?.port.postMessage({ type: 'reset' });
      closeDecoder();
      if (fmt.codec !== 'opus') return;

      const generation = ++decoderGeneration;
      void createOpusDecoder(fmt.channels, onDecoded, onDecoderError).then((decoder) => {
        if (closed || generation !== decoderGeneration) {
          decoder?.close();
          return;
        }
        if (!decoder) {
          onDecoderError(new Error('no Opus decoder available'));
          return;
        }
        decoderRef.current = decoder;
        // Packets that arrived while we were constructing, replayed in order.
        for (const packet of pendingPacketsRef.current) decoder.decode(packet);
        pendingPacketsRef.current = [];
      });
    };

    const handlePcm = (data: ArrayBuffer) => {
      const int16Array = new Int16Array(data);
      const isStereo = formatRef.current?.channels === 2;

      // Deinterleave Int16 → Float32.
      let left: Float32Array<ArrayBuffer>;
      let right: Float32Array<ArrayBuffer>;
      if (isStereo && int16Array.length >= 2) {
        const frameSamples = Math.floor(int16Array.length / 2);
        left = new Float32Array(frameSamples);
        right = new Float32Array(frameSamples);
        for (let i = 0; i < frameSamples; i++) {
          left[i] = int16Array[i * 2] / 32768;
          right[i] = int16Array[i * 2 + 1] / 32768;
        }
      } else {
        left = new Float32Array(int16Array.length);
        for (let i = 0; i < int16Array.length; i++) left[i] = int16Array[i] / 32768;
        right = left;
      }

      pushSamples(left, right);
    };

    const connectAudioWs = async () => {
      const codec = forcePcmRef.current ? 'pcm' : await detectAudioCodec();
      if (closed) return;
      // The server treats a missing ?codec= as a pre-negotiation client, so always send one.
      const requested = soloRef.current;
      const ws = new WebSocket(`${wsAudioBase}?codec=${codec === 'opus' ? 'opus,pcm' : 'pcm'}${requested ? `&solo=${encodeURIComponent(requested)}` : ''}`);
      wsAudio.current = ws;
      // Receive frames as ArrayBuffer, not Blob. Blob forces a per-frame
      // `await event.data.arrayBuffer()` in the handler below, and that async
      // yield lets concurrently-arriving frames resolve out of order — which
      // reorders PCM and produces high-frequency popping. ArrayBuffer frames
      // are available synchronously, so enqueue order matches arrival order.
      ws.binaryType = 'arraybuffer';
      ws.onopen = () => {
        if (soloRef.current !== requested) ws.send(JSON.stringify({ type: 'SOLO', channel: soloRef.current }));
      };
      ws.onclose = () => {
        // Closed on purpose, and already cleaned up. A new connection may be using the refs by now.
        if (closed) return;
        closeDecoder();
        formatRef.current = null;
        reconnectTimer = setTimeout(() => { void connectAudioWs(); }, 3000);
      };
      ws.onmessage = (event) => {
        if (closed) return;
        if (typeof event.data === 'string') {
          const fmt = parseAudioFormat(event.data);
          if (fmt) applyFormat(fmt);
          return;
        }
        if (!(event.data instanceof ArrayBuffer)) return;
        if (isPageHiddenRef.current) return;

        try {
          if (formatRef.current?.codec === 'opus') {
            // Dispatch synchronously: Opus frames carry prediction state, so reordering them
            // corrupts the decoder rather than just producing a click. The decoder's own output
            // callback is where samples meet the (possibly not-yet-built) audio graph.
            warmUp();
            const decoder = decoderRef.current;
            if (decoder) decoder.decode(event.data);
            else if (pendingPacketsRef.current.length < MAX_PENDING_PACKETS) {
              pendingPacketsRef.current.push(event.data);
            }
            return;
          }

          // Played synchronously once the context runs, so frames keep their arrival order.
          // Until then (no click yet, so the context can't resume) live frames are dropped:
          // each used to wait on its own resume(), piling up in memory and then bursting
          // into the player all at once on the first click.
          const ctx = window.audioCtx;
          if (ctx?.state === 'running' && audioAnalyserRef.current) handlePcm(event.data);
          else warmUp();
        } catch (err) {
          console.error('[Audio] Processing error:', err);
        }
      };
    };

    const ensureGraphReady = async (): Promise<boolean> => {
      const ctx = await ensureCtx();
      if (!ctx) return false;
      await ensureLiveGraph(ctx);
      return audioAnalyserRef.current !== null;
    };

    // One graph setup at a time, however many frames arrive while it waits.
    let warming: Promise<boolean> | null = null;
    const warmUp = () => {
      if (!warming) warming = ensureGraphReady().finally(() => { warming = null; });
    };

    const resumeAudio = () => {
      if (window.audioCtx && window.audioCtx.state === 'suspended') window.audioCtx.resume();
    };
    window.addEventListener('click', resumeAudio);
    void connectAudioWs();

    return () => {
      closed = true;
      if (reconnectTimer) clearTimeout(reconnectTimer);
      window.removeEventListener('click', resumeAudio);
      closeDecoder();
      formatRef.current = null;
      workletNodeRef.current?.port.postMessage({ type: 'reset' });
      wsAudio.current?.close();
      wsAudio.current = null;
    };
    // ensureCtx/ensureLiveGraph/pushSamples are stable (memoized with empty deps); listed to
    // satisfy exhaustive-deps without re-running the socket setup.
  }, [streaming, ensureCtx, ensureLiveGraph, pushSamples]);

  return {
    isAudioInitialized,
    audioAnalyser,
    playingId: nowPlaying?.id ?? null,
    nowPlaying,
    isPaused,
    getPosition,
    playbackRate,
    initAudio,
    playRawAudio,
    togglePause,
    seek,
    setRate,
    stop,
  };
}
