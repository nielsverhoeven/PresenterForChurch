// SPDX-License-Identifier: GPL-3.0-only
// Test files made on the fly: nothing here is real content.
import * as zlib from 'node:zlib';

const crcTable = Array.from({ length: 256 }, (_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c >>> 0;
});

function crc32(data: Buffer): number {
  let c = 0xffffffff;
  for (const byte of data) c = crcTable[(c ^ byte) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}

function chunk(type: string, data: Buffer): Buffer {
  const body = Buffer.concat([Buffer.from(type, 'latin1'), data]);
  const out = Buffer.alloc(body.length + 8);
  out.writeUInt32BE(data.length, 0);
  body.copy(out, 4);
  out.writeUInt32BE(crc32(body), body.length + 4);
  return out;
}

/** An RGB gradient as a PNG file. <c>seed</c> makes files differ, so that two runs do not share a stored file. */
export function png(width = 64, height = 36, seed = 0): Buffer {
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header.set([8, 2, 0, 0, 0], 8); // 8 bits, RGB
  const rows = Buffer.alloc(height * (1 + width * 3));
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      const at = y * (1 + width * 3) + 1 + x * 3;
      rows[at] = Math.round((x * 255) / (width - 1));
      rows[at + 1] = Math.round((y * 255) / (height - 1));
      rows[at + 2] = seed & 0xff;
    }
  }
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header),
    chunk('IDAT', zlib.deflateSync(rows)),
    chunk('tEXt', Buffer.from(`Comment\0pfc-e2e ${seed}`, 'latin1')),
    chunk('IEND', Buffer.alloc(0)),
  ]);
}

/** A Zefania XML file with two invented verses (book 43, chapter 3, verses 16 and 17). */
export function zefania(title: string): Buffer {
  return Buffer.from(
    `<?xml version="1.0" encoding="utf-8"?>
<XMLBIBLE biblename="${title}">
  <INFORMATION><title>${title}</title><language>eng</language><rights>Invented text for tests.</rights></INFORMATION>
  <BIBLEBOOK bnumber="43">
    <CHAPTER cnumber="3">
      <VERS vnumber="16">Verse text 16</VERS>
      <VERS vnumber="17">Verse text 17</VERS>
    </CHAPTER>
  </BIBLEBOOK>
</XMLBIBLE>
`,
    'utf-8',
  );
}
