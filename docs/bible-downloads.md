<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Downloading Bible translations

PfC can download Bible translations that anyone may use freely and put them in the library, ready for the Bible workspace.
In the app this is **File ▸ Import ▸ Download free Bibles…** (also reachable from the Bible workspace). A church with a
central server can download them there once for all computers: **Bibles ▸ Download free Bibles** in the web pages
([central-server.md](central-server.md)). The same is available as a console tool:

    pfc-bibles list                                   # the catalogue: id, language, size, name, licence
    pfc-bibles list --language nl
    pfc-bibles install SV KJV --library <library.db>  # download and store these translations
    pfc-bibles install --all --language en --library <library.db>
    pfc-bibles install --all --library <library.db>   # everything (41 translations, about 280 MB to download)

## Two lists

- The **built-in list** ships with the application: the 41 translations in the table below, each looked at by us.
- **eBible.org** is a much larger list (in December 2026 over 450 translations in about 280 languages, among them five Dutch
  and five French ones). It is fetched from [eBible.org](https://ebible.org/) when you choose it, so it needs the internet
  and it is as new as the site. Choose it under *Source* on the download page, and use the search box for a language, a name
  or an id. On the console: `pfc-bibles list --source ebible --language nl`, `pfc-bibles install NLDOV --source ebible
  --library <library.db>`.

When you use the console tool, close the app first or restart it afterwards, so that the Bible workspace shows the new
translations. The translation id in
the first column is the id in the library. Installing all translations takes about half a minute on a fast connection
and adds roughly 190 MB to the library file.

## What is in the catalogue, and why only this

The catalogue contains only texts that are **in the public domain** or published under a **Creative Commons licence that
allows free use** (CC BY, CC BY-SA). Translations that need a licence key, a purchase or permission from a publisher
are not in it and cannot be added to it: for those (most modern translations), get the licence from the publisher and
load the file you receive with *Settings → Import a Bible*.

What that means in a service:

- Public domain: no conditions.
- CC BY and CC BY-SA: free to project and to stream; the copyright line must be available with the text. PfC stores
  it in the translation's licence note. Share-alike matters only when you pass on a changed version of the text.

Every file of the built-in list is fetched over HTTPS from a fixed revision of its source and must match the size and SHA-256 recorded in
the catalogue before it is read; a file that does not match is refused and the library stays as it was.

The same licence rule holds for eBible.org: of its about 1,570 translations only those that it marks as redistributable
**and** as public domain, CC BY or CC BY-SA are shown. Texts for non-commercial use only, without permission for changes, or
under a licence of their own are left out. The site makes its files again every few weeks, so there is no fixed checksum;
instead, a file is refused when its text does not match the checksum that comes with it, or when the licence statement in the
file is not the licence in the list.

eBible.org states "public domain" for the United States. In the European Union a text is protected until 70 years after the
death of its translators. Three texts of which we know that they are not free here are left out: the Bible in Basic English,
the Croatian translation by Ivan Šarić (died 1960) and the Romanian one by Dumitru Cornilescu (died 1975). For other
texts of the twentieth century, check it before you use them.

## The built-in list

Source of the files and of the licence statements: [Open Bibles collection](https://github.com/seven1m/open-bibles), revision `3c3298f0e12b`.
The licence per translation was checked against that collection's own statements on 2026-12-21.
The catalogue itself is `src/dotnet/Pfc.Bibles.Catalog/catalog.json`.

| Id | Language | Translation | Contains | Licence | Copyright line and remarks |
|---|---|---|---|---|---|
| `SV` | Dutch | Statenvertaling (1637) | Bible | Public domain |  |
| `KJV` | English | King James Version | Bible | Public domain | Public domain outside the United Kingdom. |
| `WEB` | English | World English Bible | Bible | Public domain |  |
| `WEBBE` | English | World English Bible, British Edition | Bible | Public domain |  |
| `BSB` | English | Berean Standard Bible | Bible | Public domain | Dedicated to the public domain by its publisher. |
| `ASV` | English | American Standard Version (1901) | Bible | Public domain | In the source file the last verse of each psalm ends with the heading of the next psalm. |
| `DARBY` | English | Darby Bible | Bible | Public domain | Emphasis is marked with asterisks in the text. |
| `DRA` | English | Douay-Rheims 1899 American Edition | Bible | Public domain | Vulgate chapter and verse numbering (Psalms differ from most other translations). |
| `OEBCW` | English | Open English Bible, Commonwealth Edition | Part of the Bible | Public domain | Work in progress: not every book is present. |
| `OEBUS` | English | Open English Bible, US Edition | Part of the Bible | Public domain | Work in progress: not every book is present. |
| `LUT1912` | German | Luther Bible 1912 | Bible | Public domain |  |
| `RV1909` | Spanish | Reina Valera 1909 | Bible | Public domain |  |
| `SPNBES` | Spanish | La Biblia en Español Sencillo | Bible | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | © 2018 AudioBiblia.org / Irma Flores |
| `SPAPDT` | Spanish | Palabra de Dios para ti | Bible | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | © 2017-2022 Asociacion Biblica Latinoamericana A few verses hold only bracket marks. |
| `SPNVBL` | Spanish | Versión Biblia Libre | Bible | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | © 2018-2020 Jonathan Gallagher y Shelly Barrios de Avila |
| `ARC1911` | Portuguese | Almeida Revista e Corrigida (Lisbon, 1911) | Bible | Public domain | Historical spelling. |
| `BPM` | Portuguese (Brazil) | Bíblia Portuguesa Mundial | Bible | Public domain | The source marks this text as a draft. |
| `BLIVRE` | Portuguese (Brazil) | Bíblia Livre (Textus Receptus, 2018) | Bible | [CC BY 3.0 BR](https://creativecommons.org/licenses/by/3.0/br/) | © 2018 Diego Santos, Mario Sérgio, and Marco Teles |
| `BDL` | Portuguese (Brazil) | Bíblia Desbloqueada Literal | Bible | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | Wycliffe Associates, Brazilian Portuguese Unlocked Literal Bible 6.10 (2022); original work available at Door43 A few verses that the translation omits are stored as a single full stop. |
| `ONBV` | Portuguese (Brazil) | Biblica Open Nova Bíblia Viva 2007 | Bible | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | Biblica® Open Nova Bíblia Viva™, © 2007, 2010 by Biblica, Inc. "Biblica" is a registered trademark of Biblica, Inc., used with permission. |
| `BLT` | Portuguese (Brazil) | Bíblia Livre Para Todos | New Testament | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | © 2022 Free Bible Ministry, Inc. |
| `TFTP` | Portuguese (Brazil) | A Bíblia Sagrada, Tradução para Tradutores | New Testament | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) | © 2018 Ellis W. Deibler, Jr. Some verses are combined into ranges and stored under the first verse number. Translators' codes in square brackets and alternatives in braces are part of the text. |
| `RIV1924` | Italian | Riveduta (Luzzi, 1924) | Bible | Public domain |  |
| `VULCLEM` | Latin | Clementine Latin Vulgate | Bible | Public domain | Vulgate chapter and verse numbering (Psalms differ from most other translations). |
| `DAN1931` | Danish | Danish Bible (OT 1931, NT 1907) | Bible | Public domain |  |
| `NOR1930` | Norwegian | Norwegian Bible (1930) | Bible | Public domain | The source file carries translators' notes inside some verses, marked with an asterisk. |
| `SWE1917` | Swedish | Swedish Bible (1917) | Bible | Public domain |  |
| `FIN1938` | Finnish | Finnish Bible (1933/1938) | Bible | Public domain |  |
| `BKR` | Czech | Bible kralická | Bible | Public domain |  |
| `PBG` | Polish | Biblia Gdańska | Bible | Public domain | In the source file about 1,300 verses also hold the next verse, with its number written in the text. |
| `KAROLI` | Hungarian | Károli Bible | Bible | Public domain | The source file has õ and û where Hungarian writes ő and ű. |
| `SYNODAL` | Russian | Russian Synodal Translation | Bible | Public domain | Synodal chapter and verse numbering (Psalms differ from most other translations). |
| `CUV` | Chinese (Traditional) | Chinese Union Version (Traditional) | Bible | Public domain |  |
| `CUVS` | Chinese (Simplified) | Chinese Union Version (Simplified) | Bible | Public domain |  |
| `KOUGO` | Japanese | Japanese Kougo-yaku (Colloquial, 1954/1955) | Bible | Public domain |  |
| `BUNGO` | Japanese | Japanese Bungo-yaku (Classical) | Bible | Public domain |  |
| `KRV` | Korean | Korean Revised Version (1952/1961) | Bible | Public domain | Korean Revised Version © Korean Bible Society 1961; the society records that economic copyright expired on 31 December 2011. |
| `VIE1934` | Vietnamese | Vietnamese Cadman Bible (1934) | Bible | Public domain |  |
| `ADB` | Tagalog | Ang Dating Biblia (1905) | Bible | Public domain |  |
| `SWAHILI` | Swahili | Swahili New Testament | New Testament | Public domain | The source file carries footnote markers inside some verses. Philippians is missing. |
| `CHR` | Cherokee | Cherokee New Testament | New Testament | Public domain |  |

Only the 66 books of the Protestant canon are stored (the Bible workspace knows those); other books in a file are skipped.
Footnotes, cross-references and headings are left out. Text quality is that of the source files; the remarks name the
main defects that were seen, and there will be others. Look a translation over before you use it in a service.

## Left out on purpose

| Translation in the same collection | Why it is not in the catalogue |
|---|---|
| Bible in Basic English | Public domain in the United States, but the translator died in 1968, so the text is probably still protected in the European Union |
| Romanian Cornilescu (corrected edition) | The public-domain claim is disputed; the translator died in 1975 |
| Hebrew Leningrad Codex | Free to copy, but the file has morphology separators inside the words and no spaces between them, which makes it unfit for projection |

The built-in list has no French translation; the list of eBible.org has several.
