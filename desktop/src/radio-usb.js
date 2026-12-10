// Switches a DM-1701 that is plugged in as a serial port to USB network mode, where OpenScanner can use it.

/** CRC-16/CCITT-FALSE, as the radio's debug link uses. */
function crc16(bytes) {
  let crc = 0xffff;
  for (const b of bytes) {
    crc ^= b << 8;
    for (let i = 0; i < 8; i++) crc = (crc & 0x8000 ? (crc << 1) ^ 0x1021 : crc << 1) & 0xffff;
  }
  return crc;
}

/** A debug link request. */
function frame(command, payload = []) {
  const body = [command, 1, payload.length, 0, ...payload];
  const crc = crc16(body);
  return Buffer.from([0xa5, 0x5a, ...body, crc & 0xff, crc >> 8]);
}

/** The "RADIO" request, operation 25 (USB mode), argument 1 (network). */
const networkModeRequest = () => frame(0x0a, [25, 1]);

/** A RadioFoundry radio in serial mode. Windows reports its driver's maker, not the radio's. */
function isRadio(port, platform = process.platform) {
  return port.vendorId?.toLowerCase() === '1fc9' && port.productId?.toLowerCase() === '0094'
    && (platform === 'win32' || port.manufacturer === 'RadioFoundry');
}

/** The serial port of a radio in serial mode, or undefined. */
async function findSerial() {
  return (await require('serialport').SerialPort.list()).find(p => isRadio(p))?.path;
}

/** Switches the radio on this serial port. */
async function switchToNetwork(path) {
  const { SerialPort } = require('serialport');
  await new Promise((resolve, reject) => {
    const port = new SerialPort({ path, baudRate: 115200 }, error => {
      if (error) { reject(error); return; }
      port.write(networkModeRequest());
      // The radio leaves the bus after its reply, which can end the port with an error.
      setTimeout(() => (port.isOpen ? port.close(() => resolve()) : resolve()), 500);
    });
    port.on('error', () => {});
  });
}

module.exports = { crc16, frame, networkModeRequest, isRadio, findSerial, switchToNetwork };
