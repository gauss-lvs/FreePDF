# GAUSS-Build von FreePDF

[FreePDF](https://github.com/io7/FreePDF) ist io7s Fortführung von PDFsharp und MigraDoc unter der
MIT-Lizenz. GAUSS baut daraus die Pakete **GAUSS.FreePDF** (PDFsharp) und **GAUSS.FreePDF.Layout**
(MigraDoc) und veröffentlicht sie auf `nuget.gauss-lvs.de`. Assemblynamen und Namensräume
(`PdfSharp`, `MigraDoc`) bleiben wie bei io7 und PDFsharp.

## Branches

| Branch | Inhalt |
|---|---|
| `main` | Stand von io7, unverändert |
| `gauss` | `main` plus die GAUSS-Build-Infrastruktur; jeder Push veröffentlicht neue Pakete |

## Änderungen gegenüber io7

| Änderung | Grund |
|---|---|
| Paket-IDs `GAUSS.FreePDF`, `GAUSS.FreePDF.Layout` statt `io7.FreePDF`, `io7.FreePDF.Layout` (`src/packages/FreePDF`, `src/packages/Layout`) | Die GAUSS-Pakete sollen sich nicht mit denen von io7 verwechseln lassen. Layout hängt automatisch von `GAUSS.FreePDF` ab. |
| Paket- und Dateiversion aus `build/Version.csproj` (`src/Directory.Build.props`) | GAUSS-Schema mit vierter Stelle, siehe unten. |
| `.forgejo/workflows/release.yml`, `.config/dotnet-tools.json` (`dotnet-version-cli-gauss`) | Bau, Test und Veröffentlichung auf dem GAUSS-Runner. |
| `.github` entfernt | io7s GitHub-Workflows, Vorlagen und Sponsoring-Angaben werden hier nicht gebraucht. |
| Zeitlimits der Regressionstests vervierfacht (`src/tests/FreePDF.RegressionTests`) | Der GAUSS-Runner ist etwa fünfmal langsamer als ein Entwicklerrechner, siehe „Versionierung“. |

Die Windows-Varianten (`FreePDF.Gdi`, `FreePDF.Wpf`, `Layout.Gdi`, `Layout.Wpf`) und das
Barrierefreiheits-Werkzeug werden nicht gebaut und nicht veröffentlicht.

## Versionierung

Version = `<FreePDF-Version von io7>.<GAUSS-Zähler>`, z. B. `7.23.0.3`.

- Jeder Push auf `gauss` hebt den Zähler an, baut, testet (`FreePDF.RegressionTests`, net10.0)
  und veröffentlicht beide Pakete. Der Versions-Commit (`v7.23.0.3`) und der Tag stammen von
  `gitbot`.
- Die GAUSS-Version steht in der Paketversion und in der `FileVersion` der Assemblys.
  `AssemblyVersion` (`7.23.0.0`) und `InformationalVersion` bleiben die von io7, ebenso
  Producer/Creator im PDF (`FreePDF 7.23.0`).
- Schlägt nach dem Versions-Commit nur die Veröffentlichung fehl: Workflow „Build & Publish“
  von Hand starten; er veröffentlicht die aktuelle Version, ohne sie anzuheben.

Die Regressionstests laufen auf dem GAUSS-Runner etwa fünfmal langsamer als auf einem Entwicklerrechner.
Die festen Zeitlimits (`Elapsed < TimeSpan.FromSeconds(N)`) sind deshalb im Branch `gauss` auf das
Vierfache angehoben (z. B. 5 s → 20 s); ein Test brauchte im ersten Lauf 6,4 s statt höchstens 5 s.
Die Tests sollen quadratisches Verhalten erkennen, das Minuten statt Sekunden kostet; dafür reicht
das höhere Limit weiterhin. Betroffen sind `DamagedFileRecoveryTests`, `DecodeLimitTests`,
`EncryptedIndirectFilterTests`, `HostileSizeTests`, `SignatureVerifierTests` und
`SignatureWalkLimitTests` in `src/tests/FreePDF.RegressionTests`. Bringt eine neue io7-Version weitere
solche Limits mit, diese ebenso anheben.

## Neue FreePDF-Version von io7 übernehmen

1. Neuen Stand von io7 nach `main` holen.
2. `main` in `gauss` mergen (echter Merge, kein Rebase).
3. In `build/Version.csproj` den vorderen Teil an `src/FreePDF.Version.props` anpassen und den
   Zähler auf 0 setzen, z. B. `7.24.0.0`. Passt beides nicht zusammen, bricht der Bau mit einem
   Hinweis ab.
4. Lokal bauen und testen (siehe unten), dann `gauss` pushen. Der Workflow veröffentlicht
   `7.24.0.1`.

## Lokal bauen

```bash
dotnet build src/packages/Layout/Layout.csproj -c Release
dotnet test src/tests/FreePDF.RegressionTests/FreePDF.RegressionTests.csproj -c Release -f net10.0
dotnet pack src/packages/FreePDF/FreePDF.csproj -c Release --no-build -o .nupkgs
dotnet pack src/packages/Layout/Layout.csproj -c Release --no-build -o .nupkgs
```
