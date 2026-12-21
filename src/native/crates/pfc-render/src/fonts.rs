// SPDX-License-Identifier: GPL-3.0-only
//! The bundled font (Inter, SIL OFL 1.1, `LICENSES/OFL-1.1.txt`) and font system set-up.
//!
//! Golden frames use the bundled font only, so that they are identical on every machine.
//! The running engine additionally loads the system fonts and the `font_dirs` of `Configure`.

use cosmic_text::{fontdb, FontSystem};

/// Family name of the bundled font; the fallback for every unknown family.
pub const BUNDLED_FAMILY: &str = "Inter";

const REGULAR: &[u8] = include_bytes!("../fonts/Inter-Regular.ttf");
const BOLD: &[u8] = include_bytes!("../fonts/Inter-Bold.ttf");
const ITALIC: &[u8] = include_bytes!("../fonts/Inter-Italic.ttf");

/// Builds a font system with the bundled font and, optionally, the system fonts.
pub fn build_font_system(system_fonts: bool) -> FontSystem {
    let mut db = fontdb::Database::new();
    if system_fonts {
        db.load_system_fonts();
    }
    for data in [REGULAR, BOLD, ITALIC] {
        db.load_font_data(data.to_vec());
    }
    db.set_sans_serif_family(BUNDLED_FAMILY);
    db.set_serif_family(BUNDLED_FAMILY);
    db.set_monospace_family(BUNDLED_FAMILY);
    db.set_cursive_family(BUNDLED_FAMILY);
    db.set_fantasy_family(BUNDLED_FAMILY);
    FontSystem::new_with_locale_and_db("en-US".to_string(), db)
}

/// Scans the system fonts (slow: up to seconds on a PC with thousands of fonts) into a
/// stand-alone list of faces that can be added to a font system later, off any lock.
pub fn scan_system_faces() -> Vec<fontdb::FaceInfo> {
    let mut db = fontdb::Database::new();
    db.load_system_fonts();
    db.faces().cloned().collect()
}
