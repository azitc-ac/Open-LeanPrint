<div align="center">

<img src="docs/images/icon.png" width="88" alt="">

# Open-LeanPrint

**Four pages on one sheet — and you see the sheet before you print it.**

A free, open-source alternative to FinePrint. Runs on Windows on ARM as happily
as on Intel.

[![CI](https://github.com/azitc-ac/Open-LeanPrint/actions/workflows/ci.yml/badge.svg)](https://github.com/azitc-ac/Open-LeanPrint/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

</div>

**Install the `.msi` and print.** Setting up is the installation: it creates its
own printer along the way, and from then on *Open-LeanPrint* sits in every print
dialog on the machine like any other printer. Print to it, and the window comes up
with your document already in it — pick a layout, press Print.

A 40-page draft becomes **five sheets** at four pages a side, printed on both. The
preview is the sheet, so nothing is a surprise: page through it, right-click a page
you do not want, and print when it looks right.

What it saves you:

- **Paper and toner**, obviously — a stack of drafts turns into a handful.
- **Reading time.** Four pages on a sheet is a table of contents you can see at a
  glance; leafing through forty is not.
- **The reprint.** Wrong layout, page upside down, one page you forgot to drop —
  all of it visible before the printer starts rather than after.
- **Fiddling.** No driver to install, no settings to hunt through in three
  different dialogs, no account, nothing that phones home.

Booklets fold and staple properly, watermarks go across every sheet, and several
documents can share one sheet instead of each starting a new one.

## Why it works where the others are stopping

FinePrint and its kind install a **virtual printer driver**. Microsoft is
phasing that whole category out: Windows Protected Print only permits the in-box
IPP class driver, and on Windows on ARM, x64 print drivers are not emulated at
all. So Open-LeanPrint ships no driver. It registers a local printer that
Windows drives with its **own** IPP class driver, pointed at a loopback service —
driverless, ARM64-native, and future-proof by construction. The reasoning in
full: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## What it does

| | |
|---|---|
| <img src="docs/images/example-4up.png" width="240" alt="Four pages imposed on one A4 sheet"> | **N-up imposition.** 1, 2, 4, 9 … pages per sheet, any rows × columns, with margins, gutters and automatic rotation. Four pages here on one A4 sheet. |
| <img src="docs/images/example-booklet.png" width="240" alt="A booklet sheet showing pages 8 and 1"> | **Booklets.** Saddle-stitch ordering for fold-and-staple booklets — sheet one carries pages 8 and 1, as it must. Pair it with short-edge duplex and the printer does the rest. |
| <img src="docs/images/example-watermark.png" width="240" alt="Two pages on a sheet with a CONFIDENTIAL watermark"> | **Watermarks.** Text across every sheet, sized to the paper, in the colour and opacity you choose. |

Plus:

- **Pool several jobs** onto shared sheets — three short memos become one 4-up
  sheet, not three.
- **Drop or turn pages** before printing — type a range, or right-click a page
  in the preview to remove or rotate it.
- **Page borders** — a thin frame around each page, so four pages on a sheet
  read as four pages rather than one crowded one.
- **Save layouts as profiles** and pick them again later.
- **Duplex**, including the short-edge flip that booklets need.
- **Colour goes through.** The virtual printer does not print, it hands the
  document to one that does, so it keeps colour rather than flattening it to grey
  on the way in.
- **Live WYSIWYG preview** that re-imposes as you change anything.
- **Print and close** — printing ends the job: the pool empties and the window
  goes away, while collecting carries on in the tray. Or **save** the imposed PDF
  instead.
- **Hands-free mode** — every job you print gets imposed and printed
  automatically, no window needed.

## Getting started

Current releases are signed with a self-signed certificate (the publicly trusted
one is still being arranged), so there is a one-time trust step before the
installer will run:

1. **Trust the signer, once per machine.** From the [latest release](https://github.com/azitc-ac/Open-LeanPrint/releases/latest),
   download both the installer and `Open-LeanPrint-signing-certificate.cer`. Open
   an **Administrator** PowerShell, change to the folder you downloaded them to
   (for example `cd $HOME\Downloads`), then run:
   ```powershell
   Import-Certificate -FilePath Open-LeanPrint-signing-certificate.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
   ```
   Now run the installer. Without the trust step, Windows reports an untrusted
   publisher and refuses it — that is the expected behaviour for a self-signed
   certificate, not a fault.
2. **Use it.** Print something — anything — to **Open-LeanPrint**. The window
   comes up with it; pick a layout and press **Print and close**.

Apart from that one trust step there is nothing to configure, restart, or
driver to approve. Already have PDFs? Drop them straight on the window instead.
Once the Foundation certificate is in place, the trust step goes away for good.

### Language

The app speaks **English and German**. It follows the Windows display language;
with any other language it is in English. There is nothing to set.

The installer comes in both languages as separate files (`…-de.msi` is the
German one); what it installs is the same.

Another language is one file: copy `src/OpenLeanPrint.App/Localization/Strings.resx`
to `Strings.<language>.resx`, translate the values, and add the language to
`SatelliteResourceLanguages` in `OpenLeanPrint.App.csproj`. The tests check that
no key and no placeholder is missing.

### Privacy

Open-LeanPrint collects nothing and sends nothing — no telemetry, no update
check, no server. It does handle your documents, because that is what it is for:
[PRIVACY.md](PRIVACY.md) says exactly where they go and how long they stay.

### Code signing

Free code signing is provided by [SignPath.io](https://signpath.io/), with a
certificate from the [SignPath Foundation](https://signpath.org/). The installers
are built by [a GitHub Actions workflow](.github/workflows/release.yml) from the
tagged commit and signed from there, so a package can be traced back to the
source it came from.

> **While that certificate is being arranged**, releases carry a self-signed one
> instead. Windows will not recognise it until you say it should — the one-time
> trust step under [Getting started](#getting-started) above is the command that
> does it. A self-signed certificate establishes that the files came from the
> same place, not who that place is; the point of the Foundation certificate is
> to remove that step.

Running from source instead:

```powershell
dotnet run --project src/OpenLeanPrint.App
```

It offers to add the printer on first start, just like the installed copy —
answer yes and confirm the Windows prompt. Full walkthrough:
[docs/USER-GUIDE.md](docs/USER-GUIDE.md).

## Command line

Everything the app does is scriptable:

```powershell
openleanprint impose report.pdf out.pdf --nup 2x2 --paper A4 --margin 8 --gutter 6
openleanprint impose report.pdf book.pdf --booklet --pages 1-16
openleanprint print out.pdf --printer "Office Printer" --duplex short
openleanprint watch --nup 2x2 --printer "Office Printer"   # hands-free
```

`watch` is the one that changes your day: print from any application, and a
4-up sheet comes out of the printer.

## Building

Requires only the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet test                              # engine, capture, composition, printing
dotnet build OpenLeanPrint.Windows.sln   # everything, including the desktop app
```

The imposition engine and the capture service build and run on Linux and macOS
too; printing and the app are Windows-only and marked as such. To produce
something copyable — one self-contained executable, or an installable MSIX:

```powershell
.\scripts\New-SigningCertificate.ps1                              # once
.\scripts\Build-Installer.ps1 -CertificateSubject "CN=Your Name"  # .msi installer
.\scripts\Build-Msix.ps1 -CertificateSubject "CN=Your Name"       # .msix, app only
.\scripts\Publish-App.ps1                                         # one loose .exe
```

The **.msi** is the one to hand to someone else: it installs to Program Files,
creates the virtual printer, adds a Start-menu entry and starts Open-LeanPrint at
login. An .msix cannot create the printer — MSIX forbids install-time scripts —
so there the app asks once instead.

## Project layout

| Path | What |
|---|---|
| `src/OpenLeanPrint.Core` | Domain model and imposition engine. Platform-neutral, heavily tested. |
| `src/OpenLeanPrint.Capture` | Loopback IPP service, IPP codec, captured-folder watching. |
| `src/OpenLeanPrint.Capture.Host` | Console host that receives and stores print jobs. |
| `src/OpenLeanPrint.Compose` | Imposed sheets → output PDF, including watermarks. |
| `src/OpenLeanPrint.Print` | Output PDF → Windows printer (PDFium raster + spooler). |
| `src/OpenLeanPrint.App` | The WPF desktop app. |
| `src/OpenLeanPrint.Cli` | `openleanprint`: impose, print, watch, list-printers, sample. |
| `docs/` | Architecture, user guide, and a record of how each part was verified. |

## Status

Capture, imposition, printing, the desktop app and packaging all work and are
verified on Windows 11 ARM64. A Windows service holds the loopback port, so the
printer works from system start, with nobody logged in and with no window open.
163 automated tests; CI builds and tests on Linux and Windows.

See [docs/ROADMAP.md](docs/ROADMAP.md) for what each milestone delivered and what
is still open.

## Contributing

Contributions are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md). The
imposition engine is the stable, well-tested core; printer compatibility reports
are especially useful, since every driver has its own opinions.

## Licence

[MIT](LICENSE) © Alexander Zarenko.

PDF rendering uses [PDFium](https://pdfium.googlesource.com/pdfium/) (BSD) via
[PDFtoImage](https://github.com/sungaila/PDFtoImage) (MIT), composition uses
[PdfSharpCore](https://github.com/ststeiger/PdfSharpCore) (MIT) and parsing uses
[PdfPig](https://github.com/UglyToad/PdfPig) (Apache-2.0). Ghostscript and MuPDF
are AGPL and are deliberately avoided so Open-LeanPrint can stay permissive.
