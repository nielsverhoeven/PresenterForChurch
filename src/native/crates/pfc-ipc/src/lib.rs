// SPDX-License-Identifier: GPL-3.0-only
//! Engine protocol v1 (`schema/engine/v1/engine.proto`): the generated messages, their proto3
//! JSON mapping (used for scene files and golden frames) and the stdio framing: a 4-byte
//! little-endian length followed by the protobuf bytes.

pub mod frame;

/// Generated messages of package `pfc.engine.v1`.
#[allow(clippy::all, missing_docs)]
pub mod v1 {
    include!(concat!(env!("OUT_DIR"), "/pfc.engine.v1.rs"));
    include!(concat!(env!("OUT_DIR"), "/pfc.engine.v1.serde.rs"));
}

pub use frame::{read_message, write_message, FrameError, MAX_FRAME_BYTES};
pub use prost::Message as ProstMessage;

/// Protocol version announced in `Ready`.
pub const PROTOCOL_VERSION: u32 = 1;

#[cfg(test)]
mod tests;
