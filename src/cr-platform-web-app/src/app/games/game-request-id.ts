export function createGameRequestId(crypto: Crypto, unixMilliseconds: number): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  const fields = new DataView(bytes.buffer);
  // UUIDv7 uses the first 48 bits for Unix milliseconds in network byte order.
  fields.setUint16(0, unixMilliseconds / 0x1_0000_0000);
  fields.setUint32(2, unixMilliseconds);
  bytes[6] = (bytes[6] & 0x0f) | 0x70;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
