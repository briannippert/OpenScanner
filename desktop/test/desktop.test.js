const test = require('node:test');
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { Config, DEFAULTS, sanitize } = require('../src/config');
const { crc16, networkModeRequest, isRadio } = require('../src/radio-usb');
const { activeCalls, describe, radioConnected } = require('../src/scanner');
const { Announcer, QUIET_MS } = require('../src/notify');
const { trayMenu } = require('../src/menu');
const { ServerProcess, findPort, openLog } = require('../src/server');
const { Decoder } = require('../src/dsd');
const { addLauncher } = require('../src/launcher');
const { Firmware, classify, networkRadio, parseVersion, progress } = require('../src/firmware');

const channel = { frequency: 155.0325, alphaTag: 'SPD' };
const scanning = { status: 'SCANNING', isHardwareConnected: true, currentFrequency: 154.28 };
const receiving = { ...scanning, status: 'RECEIVING', isAudioStreaming: true, currentChannel: channel };

test('settings: unknown and wrong values are dropped, hotkeys merge', () => {
  const out = sanitize({ port: 'x', closeToTray: 1, evil: true, notifyChannels: [155, 'a'], hotkeys: { hold: 'F9' } });
  assert.equal(out.port, DEFAULTS.port);
  assert.equal(out.closeToTray, true);
  assert.equal('evil' in out, false);
  assert.deepEqual(out.notifyChannels, [155]);
  assert.deepEqual(out.hotkeys, { ...DEFAULTS.hotkeys, hold: 'F9' });
});

test('settings: are saved, and a damaged file gives the defaults', () => {
  const file = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'osd-')), 'desktop.json');
  new Config(file).update({ muted: true });
  assert.equal(new Config(file).values.muted, true);
  fs.writeFileSync(file, '{');
  assert.deepEqual(new Config(file).values, DEFAULTS);
});

test('radio: the request matches the debug link, and only the radio is switched', () => {
  assert.equal(crc16(Buffer.from('123456789')), 0x29b1);
  const frame = networkModeRequest();
  assert.equal(frame.subarray(0, 8).toString('hex'), 'a55a0a0102001901');
  assert.equal(frame.readUInt16LE(8), crc16(frame.subarray(2, 8)));
  const port = { vendorId: '1FC9', productId: '0094', manufacturer: 'RadioFoundry' };
  assert.equal(isRadio(port, 'linux'), true);
  assert.equal(isRadio({ ...port, manufacturer: 'OpenGD77' }, 'linux'), false);
  assert.equal(isRadio({ ...port, manufacturer: 'Microsoft' }, 'win32'), true);
  assert.equal(isRadio({ ...port, productId: '0096' }, 'linux'), false);
});

test('state: what is on the air, for one receiver and for a wideband SDR', () => {
  assert.deepEqual(activeCalls(scanning), []);
  assert.deepEqual(activeCalls(receiving), [{ frequency: 155.0325, name: 'SPD' }]);
  assert.deepEqual(activeCalls({ ...scanning, parallelChannels: [{ isActive: true, channel }, { isActive: false, channel: {} }] }),
    [{ frequency: 155.0325, name: 'SPD' }]);
  assert.equal(describe(null), 'Starting');
  assert.equal(describe(receiving), 'SPD');
  assert.equal(describe(scanning), 'Scanning');
  assert.equal(describe({ status: 'IDLE' }), 'No radio connected');
  const idle = { status: 'IDLE', isHardwareConnected: true };
  assert.equal(describe({ ...idle, devices: [{ enabled: true, role: 'Idle' }] }), 'No channels');
  assert.equal(describe({ ...idle, devices: [{ enabled: true, role: 'Hop' }] }), 'Stopped');
  assert.equal(describe({ ...idle, devices: [{ enabled: true, role: 'Radio' }, { enabled: true, role: 'Idle' }] }), 'No channels');
  assert.equal(radioConnected({ isHardwareConnected: true, devices: [{ role: 'Radio', isHardwareConnected: false }] }), false);
  assert.equal(radioConnected(scanning), true);
  assert.equal(radioConnected(null), false);
  assert.equal(describe({ ...scanning, status: 'MONITORING', manualHoldFrequency: 155.0325, currentChannel: channel }), 'Holding SPD');
});

test('notifications: chosen channels once per burst, tone-outs when on', () => {
  let now = 0;
  const a = new Announcer(() => now);
  const call = { frequency: 155.0325, name: 'SPD' };
  const on = { notifyChannels: [155.0325], notifyTones: true };
  assert.equal(a.forCall(call, { notifyChannels: [] }), null);
  assert.equal(a.forCall(call, on).title, 'SPD');
  now += QUIET_MS - 1;
  assert.equal(a.forCall(call, on), null);
  now += QUIET_MS;
  assert.equal(a.forCall(call, on).title, 'SPD');
  const tone = { type: 'TONE_OUT', label: 'Station 1', alphaTag: 'SFD' };
  assert.deepEqual(a.forEvent(tone, on), { title: 'Tone-out: Station 1', body: 'SFD' });
  assert.equal(a.forEvent(tone, { notifyTones: false }), null);
  assert.equal(a.forEvent({ type: 'MDC_PTT' }, on), null);
});

test('tray: follows the state', () => {
  let zone;
  const menu = trayMenu({ state: receiving, receiver: { zones: ['A', 'B'], zone: 1 }, muted: false }, { zone: z => { zone = z; } });
  const item = label => menu.find(m => m.label === label);
  assert.equal(menu[0].label, 'SPD');
  assert.equal(item('Skip call').enabled, true);
  assert.equal(item('Zone').submenu[1].checked, true);
  item('Zone').submenu[0].click();
  assert.equal(zone, 0);
  const idle = trayMenu({ state: null, receiver: { zones: [] }, muted: false }, {});
  assert.equal(idle.some(m => m.label === 'Zone'), false);
  assert.equal(idle.find(m => m.label === 'Hold').enabled, false);
});

test('server: another port when the wanted one is taken', async () => {
  const net = require('node:net');
  const busy = net.createServer();
  await new Promise(r => busy.listen(0, '127.0.0.1', r));
  const { port } = busy.address();
  assert.notEqual(await findPort(port), port);
  await new Promise(r => busy.close(r));
  assert.equal(await findPort(port), port);
});

test('server: is told to stop through its standard input', { skip: process.platform === 'win32' }, async () => {
  const bundle = fs.mkdtempSync(path.join(os.tmpdir(), 'osd-'));
  fs.mkdirSync(path.join(bundle, 'server'));
  const marker = path.join(bundle, 'released');
  // Stands in for the server: answers the readiness check, and finishes its work when its input closes.
  fs.writeFileSync(path.join(bundle, 'server', 'OpenScanner.Server'), `#!${process.execPath}
const url = new URL(process.argv[3]);
require('http').createServer((q, r) => r.end('{}')).listen(+url.port, url.hostname);
process.stdin.resume().on('end', () => { require('fs').writeFileSync(${JSON.stringify(marker)}, process.env.Radio__Provider); process.exit(0); });
`, { mode: 0o755 });
  const server = new ServerProcess({ bundle, home: path.join(bundle, 'home') });
  let ready = false;
  server.on('ready', () => { ready = true; });
  // A second start before the first has its port must not leave two servers running, or move to another port.
  const wanted = await findPort(0);
  await Promise.all([server.start(['DM1701'], wanted), server.start(['DM1701', 'RTL-SDR'], wanted)]);
  assert.equal(ready, true);
  assert.equal(new URL(server.url).port, String(wanted));
  await server.stop();
  assert.equal(fs.readFileSync(marker, 'utf8'), 'DM1701+RTL-SDR');
});

test('settings: one receiver or both, never none', () => {
  assert.deepEqual(sanitize({}).receivers, ['DM1701', 'RTL-SDR']);
  assert.deepEqual(sanitize({ receivers: ['RTL-SDR', 'HackRF', 'DM1701'] }).receivers, ['DM1701', 'RTL-SDR']);
  const sdr = sanitize({ receivers: ['RTL-SDR'] });
  assert.deepEqual(sanitize({ receivers: [] }, sdr).receivers, ['RTL-SDR']);
});

test('packaging: the icons and the desktop name are where electron-builder looks', () => {
  const pkg = require('../package.json');
  for (const icon of [pkg.build.icon, pkg.build.mac.icon]) {
    const file = path.join(__dirname, '..', icon);
    assert.equal(fs.readFileSync(file).readUInt32BE(16), 1024);      // the width in a PNG's header
    // An ignored icon is there when building locally and missing in CI, where Electron's own is used instead.
    assert.throws(() => execFileSync('git', ['check-ignore', '-q', file], { cwd: __dirname }), { status: 1 });
  }
  assert.match(pkg.desktopName, /^[\w-]+\.desktop$/);
});

test('menu entry: shows the icon, and leaves one that another program made', () => {
  const dataHome = fs.mkdtempSync(path.join(os.tmpdir(), 'osd-'));
  const options = { appImage: '/home/a b/Open$canner.AppImage', dataHome, icon: path.join(__dirname, '..', 'src', 'assets', 'icon.png'), name: 'openscanner-desktop.desktop' };
  addLauncher(options);
  const file = path.join(dataHome, 'applications', options.name);
  const entry = fs.readFileSync(file, 'utf8').split('\n');
  assert.ok(entry.includes('Exec="/home/a b/Open\\$canner.AppImage"'));
  assert.ok(entry.includes('StartupWMClass=openscanner-desktop'));
  assert.ok(fs.existsSync(entry.find(line => line.startsWith('Icon=')).slice(5)));
  fs.writeFileSync(path.join(dataHome, 'applications', 'appimagekit_1.desktop'), '[Desktop Entry]\nStartupWMClass=openscanner-desktop\n');
  addLauncher(options);
  assert.equal(fs.existsSync(file), false);
});

/** A dsd-fme download from a local server, unpacked by a stand-in for tar. */
async function fakeDecoder(t, { sha256, extract } = {}) {
  const data = Buffer.from('a zip');
  const http = require('node:http').createServer((_q, r) => r.end(data));
  await new Promise(r => http.listen(0, '127.0.0.1', r));
  t.after(() => http.close());
  const home = fs.mkdtempSync(path.join(os.tmpdir(), 'osd-'));
  const decoder = new Decoder({
    home, platform: 'win32',
    build: { version: '1', url: `http://127.0.0.1:${http.address().port}/`, sha256: sha256 ?? createHash('sha256').update(data).digest('hex') },
    extract: extract ?? (async (_zip, dir) => {
      fs.mkdirSync(path.join(dir, 'dsd-fme-portable', 'dsd-fme'), { recursive: true });
      fs.writeFileSync(path.join(dir, 'dsd-fme-portable', 'dsd-fme', 'dsd-fme.exe'), '');
    }),
  });
  return { decoder, home };
}

test('decoder: is downloaded, checked and found', async t => {
  const { decoder, home } = await fakeDecoder(t);
  assert.equal(decoder.found, false);
  await Promise.all([decoder.install(), decoder.install()]);
  assert.equal(decoder.found, true);
  assert.deepEqual(fs.readdirSync(home), ['dsd-fme-1']);
  assert.deepEqual(fs.readdirSync(path.join(home, 'dsd-fme-1')), ['dsd-fme-portable']);
});

test('decoder: another file than expected is never unpacked, and a failure leaves nothing', async t => {
  let unpacked = false;
  const wrong = await fakeDecoder(t, { sha256: '00', extract: async () => { unpacked = true; } });
  await assert.rejects(wrong.decoder.install(), /not the expected file/);
  assert.equal(unpacked, false);
  const broken = await fakeDecoder(t, { extract: async () => { throw new Error('disk full'); } });
  await assert.rejects(broken.decoder.install(), /disk full/);
  for (const { decoder, home } of [wrong, broken]) {
    assert.equal(decoder.found, false);
    assert.deepEqual(fs.readdirSync(home), []);
  }
});

// ---------------------------------------------------------------- radio firmware

const image = Buffer.from('firmware image');
const ours = { version: 'openscanner-2', git: 'a4b7d594', git_time: 1000, image: {
  file: 'fw.bin', size: image.length, sha256: require('node:crypto').createHash('sha256').update(image).digest('hex') } };
const dm1701 = { board: 'DM-1701', git: 'a4b7d594', git_time: '1000' };

test('firmware: which radios are offered the update', () => {
  assert.equal(classify(dm1701, ours), 'update');
  assert.equal(classify({ ...dm1701, git: 'a4b7d594-dirty', git_time: '2000' }, ours), 'update');   // our base, built later
  assert.equal(classify({ ...dm1701, patch: 'openscanner-1' }, ours), 'update');
  assert.equal(classify({ ...dm1701, patch: 'openscanner-2' }, ours), 'current');
  assert.equal(classify({ ...dm1701, patch: 'openscanner-3', git: 'ffff', git_time: '9999' }, ours), 'current');
  assert.equal(classify({ ...dm1701, git: '11112222', git_time: '900' }, ours), 'update');
  assert.equal(classify({ ...dm1701, git: '11112222', git_time: '1001' }, ours), 'newer');
  assert.equal(classify({ board: 'DM-1701', git: 'unknown' }, ours), 'newer');
  assert.equal(classify({ ...dm1701, board: 'MD-UV380' }, ours), 'other');
});

test('firmware: reads the version reply, also in pieces and after noise', () => {
  const text = Buffer.from('git=a4b7d594\nboard=DM-1701\noff=\n');
  const body = Buffer.concat([Buffer.from([0x82, 1, text.length + 1, 0, 0]), text]);
  const crc = crc16(body);
  const reply = Buffer.concat([Buffer.from('noise'), Buffer.from([0xa5, 0x5a]), body, Buffer.from([crc & 0xff, crc >> 8])]);
  assert.deepEqual(parseVersion(reply), { git: 'a4b7d594', board: 'DM-1701', off: '' });
  assert.equal(parseVersion(reply.subarray(0, -1)), null);
  reply[20] ^= 1;
  assert.equal(parseVersion(reply), null);
});

test('firmware: the radio is found by its adapter, not by a 13.x address alone', () => {
  const a = { family: 'IPv4', address: '13.1.2.3', mac: '02:44:01:02:03:04' };
  assert.equal(networkRadio({ usb0: [a] }), '12.1.2.3');
  assert.equal(networkRadio({ eth0: [{ ...a, mac: '00:11:22:33:44:55' }] }), null);
});

test('firmware: follows the flashing tool', () => {
  assert.deepEqual(progress('Put the Baofeng DM-1701 in its bootloader now: ...'), { phase: 'bootloader' });
  assert.deepEqual(progress('         erase sector 3 at 0x0800C000'), { phase: 'writing', percent: 0 });
  assert.deepEqual(progress('writing  346/691 blocks (50%)'), { phase: 'writing', percent: 50 });
  assert.equal(progress('codec    KEEP: ...'), null);
});

/** An app bundle whose flashing tool runs this script, and a radio that answers what `radio.version` says. */
function fakeFirmware(script, restartMs = 100, bytes = image) {
  const bundle = fs.mkdtempSync(path.join(os.tmpdir(), 'osd-'));
  fs.mkdirSync(path.join(bundle, 'bin'));
  fs.mkdirSync(path.join(bundle, 'firmware'));
  fs.writeFileSync(path.join(bundle, 'firmware', 'rfoundry-dm1701-x.json'), JSON.stringify(ours));
  fs.writeFileSync(path.join(bundle, 'firmware', 'fw.bin'), bytes);
  const calls = path.join(bundle, 'calls');
  fs.writeFileSync(path.join(bundle, 'bin', 'rfoundry'), `#!/bin/sh\necho "$@" >> '${calls}'\n[ "$1" = key ] && exit 0\n${script}\n`, { mode: 0o755 });
  const radio = { version: dm1701 };
  let unfinished = false;
  const firmware = new Firmware({
    bundle, restartMs, unfinished: { get: () => unfinished, set: v => { unfinished = v; } },
    read: async () => radio.version && { port: 'udp:12.1.2.3', version: radio.version },
  });
  return { firmware, radio, calls: () => (fs.existsSync(calls) ? fs.readFileSync(calls, 'utf8').trim().split('\n') : []), unfinished: () => unfinished };
}
const posix = { skip: process.platform === 'win32' };

test('firmware: saves the key first, installs without reporting, and checks the radio', posix, async () => {
  const f = fakeFirmware('echo "Put the radio in its bootloader now"; echo "   erase sector 3"; echo "writing  1/1 blocks (100%)"');
  const phases = [];
  f.firmware.on('change', s => {
    if (phases.at(-1) !== s.phase) phases.push(s.phase);
    if (s.phase === 'checking') f.radio.version = { ...dm1701, patch: 'openscanner-2' };
  });
  assert.equal(await f.firmware.check(), 'update');
  await f.firmware.install();
  assert.deepEqual(phases, ['update', 'preparing', 'bootloader', 'writing', 'checking', 'done']);
  const [key, flash] = f.calls();
  assert.match(key, /^key .*--save/);
  assert.match(flash, /^flash .*fw\.bin .*--no-reporting/);
  assert.equal(f.unfinished(), false);
});

test('firmware: an install that stops halfway can be finished without a running radio', posix, async () => {
  const f = fakeFirmware('echo "   erase sector 3"; echo "error: USB error while flashing" >&2; exit 2');
  await f.firmware.check();
  f.firmware.on('change', s => { if (s.phase === 'writing') f.radio.version = null; });
  await f.firmware.install();
  assert.equal(f.firmware.state.phase, 'failed');
  assert.equal(f.firmware.state.message, 'USB error while flashing');
  assert.equal(await f.firmware.check(), 'unfinished');
  await f.firmware.install();
  assert.equal(f.calls().length, 3);       // the key came from the first try
  assert.doesNotMatch(f.calls()[2], /--port/);
  f.radio.version = dm1701;
  assert.equal(await f.firmware.check(), 'update');
  assert.equal(f.unfinished(), false);
});

test('firmware: cancelling before anything is written leaves nothing to finish', posix, async () => {
  const f = fakeFirmware('echo "Put the radio in its bootloader now"; exec sleep 30');
  await f.firmware.check();
  f.firmware.on('change', s => { if (s.phase === 'bootloader') f.firmware.cancel(); });
  await f.firmware.install();
  assert.equal(f.firmware.state.phase, 'update');
  assert.equal(f.unfinished(), false);
});

test('firmware: nothing is installed on a newer or another radio', posix, async () => {
  for (const version of [{ ...dm1701, git: 'ffff0000', git_time: '5000' }, { ...dm1701, board: 'MD-380' }]) {
    const f = fakeFirmware('exit 0');
    f.radio.version = version;
    await f.firmware.check();
    await f.firmware.install();
    assert.deepEqual(f.calls(), []);
  }
});

test('firmware: a damaged image is never flashed', posix, async () => {
  const f = fakeFirmware('exit 0', 100, Buffer.from('firmware imagE'));
  assert.equal(await f.firmware.check(), 'update');
  await f.firmware.install();
  assert.equal(f.firmware.state.phase, 'failed');
  assert.match(f.firmware.state.message, /checksum/);
  assert.deepEqual(f.calls(), []);
});

test('server log: kept across restarts, and moved aside once it is big', async () => {
  const file = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'osd-')), 'server.log');
  const write = async (text, limit) => {
    const log = openLog(file, limit);
    log.end(text);
    await new Promise(r => log.on('finish', r));
  };
  await write('first run\n');
  await write('second run\n');
  assert.match(fs.readFileSync(file, 'utf8'), /first run[\s\S]*second run/);
  await write('third run\n', 10);
  assert.match(fs.readFileSync(`${file}.1`, 'utf8'), /second run/);
  assert.doesNotMatch(fs.readFileSync(file, 'utf8'), /first run/);
});
