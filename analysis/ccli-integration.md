<!-- SPDX-License-Identifier: GPL-3.0-only -->
# CCLI SongSelect: what an integration can and cannot be

Status: researched and built on 2026-12-21 (session 14). Sources were read on that day; check them again before
changing the approach, because a provider can change its terms and its site at any time.

## Question

Can Presenter for Church (PfC) get songs straight from CCLI SongSelect, with all the information that belongs to a
song, so that an operator can put them in a service?

## Findings

1. **There is no API a new product can get.** CCLI has an official "SongSelect Partner API" (OAuth 2.0 with PKCE,
   a subscription key per partner, rate limits). Its own documentation now opens with the statement that the partner
   programme has been retired and that no new partners are accepted. Existing partners keep their access. An
   open-source project reported that CCLI declined to cooperate when asked. So an API integration is not available to
   PfC today. [1] [2]
2. **What a subscriber may do** is laid down in the SongSelect terms of use (version for this region, updated
   30 October 2026) [3]. In our words:
   - the service is online access to, and **download of**, lyric sheets, chord sheets and lead sheets;
   - use is limited to the subscriber's own church activities, and the service and its content may not be copied,
     passed on or opened to third parties other than as the terms allow;
   - there is a download limit (100 lyric downloads per week; 200 distinct chord and lead sheets per term);
   - the account's passwords stay with the subscriber;
   - notices that the service puts on what it delivers must not be removed or hidden;
   - all copy activity that follows from using the service has to be reported to CCLI;
   - a valid church copyright licence is a condition for the service.
3. **The site protects itself against automated clients** (bot detection at sign-in). Reading pages with a script,
   or sending requests on the user's behalf, goes around the route the terms describe (view and download) and around
   that protection.
4. **The downloads are plain files** with a stable, simple layout: the lyrics text (title, labelled sections, a
   footer with the authors, the CCLI song number, the copyright lines, a notice and the licence number), the
   `.usr` "SongSelect Import File", and ChordPro for chord sheets. Other presentation and planning tools import
   exactly these files.

## Decision taken in this build (for Niels to review)

PfC does **not** scrape SongSelect and does **not** call any CCLI interface. It does this instead:

- The screen *Import from SongSelect* shows the SongSelect site in the platform's own web view (WebView2 on Windows)
  next to a list of downloaded songs. The user signs in, searches and presses SongSelect's own download button.
- PfC watches the download folder while that screen is open, reads the downloaded file, shows what it found (title,
  authors, CCLI song number, copyright, sections) and stores it in the library when the user presses **Import**. The
  song can go into the open service in the same step.
- A file picker and "paste copied lyrics" do the same for a download made in another browser or for the text the
  lyrics page copies to the clipboard.

Why this stays within the terms: every song is fetched by the signed-in subscriber, with the site's own download
function, one at a time; it counts towards the download limit as the terms intend; PfC never sees the password, runs no
script inside the pages and does not read them; the copyright line and the CCLI song number travel with the song, and
PfC already prints the copyright and the licence number in the slide footer and logs every song that goes live for the
CCLI report.

What was deliberately **not** built, and why:

| Not built | Reason |
|---|---|
| Reading the open song page (DOM) when the user presses Import | Automated extraction of page content; not the download the terms grant, breaks when the site changes, and is the kind of use the site's bot protection is there to stop |
| Searching SongSelect from PfC's own search box | Needs the partner API, which is closed to new partners |
| Pressing the site's download button from PfC | Automating the site; the user's own click is the clear, defensible line |
| Storing the SongSelect password or session outside the web view | The terms keep credentials with the subscriber; the web view keeps its own profile like any browser |
| Automatic usage reporting to CCLI | There is no reporting interface for non-partners; the CSV report stays the route |

## What is stored

Title, authors, copyright line (with the administrator when the file names one), CCLI song number, the sections with
their labels, and the origin (`ccli:<number>`) so that the same song is recognised later. Key, tempo and themes are read
when a file has them and shown on the screen, but the library has no fields for them yet. The CCLI **licence** number in
a file's footer is not copied: it is a setting of the installation.

A song whose CCLI number is already in the library (also one that came from the legacy import) is offered as
"already in the library"; importing it replaces text and credits and keeps the song's id, songbook, language and the
arrangements that still fit.

## Limits and open points

- Not yet tried with a real SongSelect account: sign-in inside the web view (the site's bot check may refuse an
  embedded browser; then *Open in my own browser* gives the same result through the watched download folder) and the
  exact wording of today's lyrics download. The parser is tolerant, and its tests use invented text.
- While the keyboard focus is inside the web view, the live shortcuts (F1 to F4, the page keys) do not reach PfC: click
  in the PfC part of the window or in the main window first. Do not import songs with this screen during a service.
- On macOS the web view may not save downloads; use *Open in my own browser* there.
- The embedded browser exists on Windows and macOS. On Linux the screen offers the user's own browser.
- If CCLI reopens its partner programme, an API integration (search in PfC, automatic reporting) becomes possible and
  would replace the browser. Asking CCLI is an action for Niels as licence holder.

## Sources

1. SongSelect Partner API documentation (public Postman collection), introduction: programme retired, no new partners.
   <https://documenter.getpostman.com/view/604633/TzseGkmA>
2. CCLI help centre, "Can SongSelect link directly to my church presentation software?"
   <https://support-ccli-us.helpscoutdocs.com/article/325-can-songselect-link-directly-to-my-church-presentation-software>
3. SongSelect Terms of Use. <https://songselect.ccli.com/about/termsofuse>
4. CCLI website terms of use. <https://ccli.com/terms-of-use/>

A public discussion in another open-source project (not named here, see the private notes) reports that CCLI declined a
request to cooperate and tightened its bot protection when automated use appeared.
