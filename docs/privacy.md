<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Privacy policy

Presenter for Church (PfC) has no telemetry, no crash reports, no advertising and no check for updates. The project receives no data
from the application. Songs, services, settings and logs stay on your own computer, unless you use one of the
connections below.

## What the application sends, and when

| Connection | When | What goes where |
|---|---|---|
| NDI sources | An output has NDI on (the default) and the NDI runtime is installed | The picture of that output and the name of the source, to receivers in your own network. Switch it off per output on *Settings → Outputs* |
| Remote app | From the start of the application, on the local network | The application announces itself with mDNS (name, address, port and the fingerprint of its certificate). Paired phones get the service, the text and the pictures of the show. A phone gets access only after you allow it on the computer |
| Bible download | You open the list of the internet or download a translation | A normal web request to [eBible.org](https://ebible.org) or GitHub, which see your IP address |
| SongSelect | You open the SongSelect screen | The web page of CCLI in a built-in browser (Microsoft Edge WebView2 on Windows). What you type there goes to CCLI |
| Central server | You connect the application to a PfC Central server | The name of your computer and the library sync, to the server you entered. By default it syncs at every start. Your own songs and themes go to the server only with *Send my changes to the server* on |
| AI tools | You switch on access for AI tools | What the tool asks for, such as song texts and pictures of the outputs. The tool passes it on to its own provider |

The privacy policies of those parties apply to what they receive: [CCLI](https://ccli.com),
[Microsoft](https://privacy.microsoft.com/privacystatement), [GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement),
[eBible.org](https://ebible.org), and the provider of your AI tool.

## PfC Central

A PfC Central server is run by a church or another organisation, not by this project. It stores the accounts (name, e-mail address,
optional profile photo), the devices and the shared library. Whoever runs the server is responsible for that data; ask
them about it. The project has no access to it.

## Questions

Ask them in an [issue](https://github.com/nielsverhoeven/PresenterForChurch/issues), without personal data in it: issues are public.
