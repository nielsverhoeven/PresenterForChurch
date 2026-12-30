// SPDX-License-Identifier: GPL-3.0-only
//! Writes the Windows file properties (product name and version) into `pfc-engine.exe`. Every binary of a release carries the
//! same two values, which code signing checks (`docs/code-signing-policy.md`). Does nothing on other systems.

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-env-changed=PFC_VERSION");
    #[cfg(windows)]
    windows_file_properties();
}

#[cfg(windows)]
fn windows_file_properties() {
    // The same rule as `VERSION` in src/engine.rs.
    let version = std::env::var("PFC_VERSION")
        .unwrap_or_else(|_| std::env::var("CARGO_PKG_VERSION").expect("set by cargo"));
    let mut resource = winresource::WindowsResource::new();
    resource
        .set("ProductName", "Presenter for Church")
        .set("FileDescription", "Presenter for Church render engine")
        .set("ProductVersion", &version)
        .set("FileVersion", &version)
        .set("LegalCopyright", "Presenter for Church contributors")
        .set("OriginalFilename", "pfc-engine.exe");
    resource
        .compile()
        .expect("the Windows resource compiler (rc.exe) could not write the file properties");
}
