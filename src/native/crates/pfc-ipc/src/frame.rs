// SPDX-License-Identifier: GPL-3.0-only
//! Length-prefixed framing: `u32` little-endian byte count, then the protobuf message.

use prost::Message;
use std::io::{self, Read, Write};

/// Largest accepted frame (16 MiB). Scenes are tiny; anything bigger is a protocol error.
pub const MAX_FRAME_BYTES: usize = 16 * 1024 * 1024;

#[derive(Debug)]
pub enum FrameError {
    /// The stream ended cleanly at a frame boundary.
    Eof,
    /// The announced length exceeds [`MAX_FRAME_BYTES`].
    TooLarge(usize),
    /// The payload is not a valid message.
    Decode(prost::DecodeError),
    Io(io::Error),
}

impl std::fmt::Display for FrameError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            FrameError::Eof => write!(f, "end of stream"),
            FrameError::TooLarge(n) => write!(f, "frame of {n} bytes exceeds the limit"),
            FrameError::Decode(e) => write!(f, "invalid message: {e}"),
            FrameError::Io(e) => write!(f, "i/o error: {e}"),
        }
    }
}

impl std::error::Error for FrameError {}

/// Reads one frame. `Err(Eof)` only when the stream ends before the first length byte; a
/// stream that ends inside a frame is an `Io` error (`UnexpectedEof`).
pub fn read_message<M: Message + Default, R: Read>(r: &mut R) -> Result<M, FrameError> {
    let mut len_bytes = [0u8; 4];
    let mut got = 0;
    while got < 4 {
        match r.read(&mut len_bytes[got..]) {
            Ok(0) if got == 0 => return Err(FrameError::Eof),
            Ok(0) => {
                return Err(FrameError::Io(io::Error::new(
                    io::ErrorKind::UnexpectedEof,
                    "stream ended inside a length prefix",
                )))
            }
            Ok(n) => got += n,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(FrameError::Io(e)),
        }
    }
    let len = u32::from_le_bytes(len_bytes) as usize;
    if len > MAX_FRAME_BYTES {
        return Err(FrameError::TooLarge(len));
    }
    let mut buf = vec![0u8; len];
    r.read_exact(&mut buf).map_err(FrameError::Io)?;
    M::decode(buf.as_slice()).map_err(FrameError::Decode)
}

/// Writes one frame and flushes, so that the peer sees it at once.
pub fn write_message<M: Message, W: Write>(w: &mut W, msg: &M) -> io::Result<()> {
    let len = msg.encoded_len();
    if len > MAX_FRAME_BYTES {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "message exceeds the frame limit",
        ));
    }
    let mut buf = Vec::with_capacity(4 + len);
    buf.extend_from_slice(&(len as u32).to_le_bytes());
    msg.encode(&mut buf)
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidInput, e.to_string()))?;
    w.write_all(&buf)?;
    w.flush()
}
