// SPDX-License-Identifier: GPL-3.0-only
//! Compiles `schema/engine/v1/engine.proto` with the pure-Rust `protox` compiler (no system
//! `protoc` needed) and generates the prost messages plus the proto3 JSON mapping (pbjson).

use prost::Message;
use std::path::PathBuf;

fn main() {
    let manifest = PathBuf::from(std::env::var("CARGO_MANIFEST_DIR").expect("manifest dir"));
    let schema_dir = manifest.join("../../../../schema/engine/v1");
    let proto = schema_dir.join("engine.proto");
    println!("cargo:rerun-if-changed={}", proto.display());
    println!("cargo:rerun-if-changed=build.rs");

    let fds = protox::compile(["engine.proto"], [&schema_dir]).expect("compiling engine.proto");
    let out = PathBuf::from(std::env::var("OUT_DIR").expect("out dir"));

    let mut config = prost_build::Config::new();
    config
        .compile_fds(fds.clone())
        .expect("generating messages");

    let descriptor_bytes = fds.encode_to_vec();
    pbjson_build::Builder::new()
        .out_dir(&out)
        .register_descriptors(&descriptor_bytes)
        .expect("registering descriptors")
        .build(&[".pfc.engine.v1"])
        .expect("generating JSON mapping");
}
