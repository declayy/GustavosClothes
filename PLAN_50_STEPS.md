# GustavosClothes → GustavosMultiAssetTool — Abschlussprogramm (50+ Schritte, 5 Analyse-Durchgänge)

> Ziel: Das Projekt auf **11/10** in den vier Kategorien **Funktionalität, Optik, Architektur,
> Fehlerfreiheit** bringen. Dazu wird das gesamte Projekt **fünfmal separat analysiert**; die
> Funde jedes Durchgangs werden in diesem Plan erfasst und **vollständig gefixt**. Läuft über
> die gesamte Schlafphase (autonome Nachtarbeit, verifiziert per `dotnet build` + Tests).
>
> **Kategorien-Legende:** ◈ Funktionalität · 🎨 Optik · 🏗 Architektur · 🛡 Fehlerfreiheit

## PHASE 0 — Baseline (bereits erledigt) ✅
- [x] 1. Projektstruktur & Doku analysiert · Baseline-Build (0 Fehler) · **27/27 Tests grün**
- [x] 2. Schwachstellen-Karte: Audit App / Lizenz / Builder / Engine (drei Sub-Agenten)

---

## DURCHGANG 1 — „Sicherheitsnetz“ (Fehlerfreiheit zuerst) 🛡

### Analyse 1 (Schritt 3)
- [x] 3. Analyse 1: Datenverlust-, Reaktions- & Thread-Sicherheits-Funde gesammelt (Autosave,
       HWID-Mismatch, Login-Race, Cache-Race, Settings-Resets, LogCrash, toter Code)

### Fixes aus Durchgang 1
- [x] 4. 🛡 Autosave nicht mehr löschen wenn „Nein“ (Datenverlust-Bug) — `MainWindow.TryOfferAutosaveRecovery`
- [x] 5. 🛡 Deaktivierung nutzt native HWID als Quelle der Wahrheit (Server-Slot-Freigabe)
- [x] 6. 🛡 Login: `_closed`-Guard + Cancelation + Doppelklick-Sperre (kein Geister-MainWindow)
- [x] 7. 🛡 `GameCacheService` atomar unter Lock + Ordner-Wechsel-Guard + volatile
- [x] 8. 🛡 `AppSettings`: korrupte Datei wird gesichert statt stumm zurückgesetzt (+Toast)
- [x] 9. 🛡 `LogCrash`: Log-Größe begrenzen (max ~8 MB/Tag) + atomare Appends
- [x] 10. 🛡 `ArchiveService._existenceCache` Thread-sicher absichern
- [x] 11. 🛡 Dead Code entfernen (`cacheable`-Konstante, kommentierte Blöcke, tote Deactivate-Zeile)

---

## DURCHGANG 2 — „Architektur“ (eine Quelle der Wahrheit) 🏗

### Analyse 2 (Schritt 12)
- [x] 12. Analyse 2: Architektur-Funde — doppelte URL-Konstanten, fehlende DI/zentrale Config,
        `WorkbenchContext`-Fassade, Seitenerstellung per Switch, statischer Zustand

### Fixes aus Durchgang 2
- [x] 13. 🏗 `AppConfig` (LicenseApiBase, Product, UpdateOwner/Repo, BuyUrl) anlegen
- [x] 14. 🏗 `LoginWindow` + `SettingsPage` + `UpdateChecker` auf `AppConfig` umstellen
- [x] 15. 🏗 `WorkbenchContext` als echten State-Owner etablieren (Static-Workbench ablegen)
- [x] 16. 🏗 Seiten-Erzeugung zentralisieren (Factory statt 15-zeiligem Switch in `NavigateTo`)
- [x] 17. 🏗 AppStart: Fehlerbehandlung differenzieren (nur CodeWalker intern still, Rest hart)
- [x] 18. 🏗 `Environment.Exit`-Pfad entschärfen (graceful shutdown, Timeout für PreviewThread)

---

## DURCHGANG 3 — „Funktionalität“ (Asset-Tool komplett) ◈

### Analyse 3 (Schritt 19)
- [ ] 19. Analyse 3: Funktions-Funde — Codec-Lücken (BC7/BC2/BC4/BC5), Update ohne Checksumme,
        Lizenz-Token ohne Frische-Check, Feature-Stubs, Multi-Asset-Lücken
- [ ] 20. ◈ **BC7-Decoder** implementieren (8 Modes, nativ) — modernste Texturen lesbar
- [ ] 21. ◈ **BC2/BC4/BC5-Encoder** implementieren (neben existierendem BC1/BC3)
- [ ] 22. ◈ Codec-Erweiterungstests (BC7 vs Magick, neue Encoder round-trip) — Testmatrix grün
- [ ] 23. ◈ Update: SHA-256-Asset-Checksumme lesen + Download verifizieren
- [ ] 24. ◈ Update: `ApplyAndRestart` mit Fehlercode-Prüfung + sichtbarem Status
- [ ] 25. 🛡 `gc_unlock`: Token-Frische (issuedAt ≤24 h) + Ablauf prüfen (Replay-Schutz)
- [ ] 26. 🛡 worker.js: Constant-Time-Admin-Secret + Frische-Fenster serverseitig
- [ ] 27. ◈ Multi-Asset: AssetCatalog-Typen konsistent (Clothing/Vehicle/Weapon/Aircraft/Boat/MLO)
- [ ] 28. ◈ `TattooUvMeshExtractor` lokalisieren bzw. App-seitig implementieren

---

## DURCHGANG 4 — „Optik“ (11/10 Look & Feel) 🎨

### Analyse 4 (Schritt 29)
- [ ] 29. Analyse 4: Design-Funde — statischer „PRO“-Chip, fehlender User-Badge, toter Status-Kanal,
        Inline-Styles vs. Theme-Vereinheitlichung, Dashboard-Tiles, Kachel-Icons
- [ ] 30. 🎨 Lizenz-Chip lebt: echte Tier/Username/Expiry aus `LicenseResult`
- [ ] 31. 🎨 User-Badge + Projektname in der TopBar
- [ ] 32. 🎨 Status-Kanal: `SetStatus` → Toasts anbinden (keine stummen Seiten mehr)
- [ ] 33. 🎨 `RefreshTitleBar()` implementieren + bei Projektwechsel aufrufen
- [ ] 34. 🎨 Theme-Audit: hartkodierte Farben durch Ressourcen ersetzen, Konsistenz `Colors.xaml`
- [ ] 35. 🎨 Dashboard- & Studio-Kacheln: einheitliche Höhe/Spacing/Overlay, fehlende Tiles-Icons
- [ ] 36. 🎨 Login- & Settings-Screens auf Branding-Pass bringen (Fokus, Spacing, Buttons)

---

## DURCHGANG 5 — „Fehlerfreiheit & Verifikation“ (Endabnahme) 🛡

### Analyse 5 (Schritt 37)
- [ ] 37. Analyse 5: Sweep über Projekt — Warnungen, Edge-Cases, Race conditions, Ressourcen-Leaks,
        Null-Checks, UI-Thread-Zugriffe, Build-Artefakte im Repo

### Fixes aus Durchgang 5
- [ ] 38. 🛡 Nullable-Warnungen in `GustavosClothes.Engine.Tests` beheben (7 Warnungen → 0)
- [ ] 39. 🛡 `App.OnExit`: in-flight Speichern/Build vor Beenden abwarten (sanft)
- [ ] 40. 🛡 `DispatcherUnhandledException`: CodeWalker-Fälle still, Rest State-Safe + Neustart
- [ ] 41. 🛡 UI-Thread-Zugriffe im Background absichern (`Dispatcher`-Muster prüfen)
- [ ] 42. 🛡 Repo-Artefakte entfernen (`Styles.xaml.backup`, `CodeWalker.dll.bak`, `Tools/*.log`)
- [ ] 43. 🏗 Release-Automation: `build_gc.ps1` (Modulliste + Fehlererkennung), tote Skripte raus
- [ ] 44. 🏗 `.gitignore` erweitern (neue Artefakte) + README/Doku konsistent
- [ ] 45. ◈ Finaler Funktions-Sweep: Dashboard-Quickstart, Build-Flow, Import/Export, Update-Flow

---

## PHASE Z — Endabnahme & Bericht ✅
- [ ] 46. Gesamt-Verifikation: `dotnet build` 0 Fehler · alle Tests grün · Start im Debug
- [ ] 47. Plan-Punkte abhaken (Ist-Report je Kategorie: Funktionalität/Optik/Architektur/Fehlerfreiheit)
- [ ] 48. **`ERGEBNISBERICHT.md`** schreiben: alle Fixes, Dateien, Zeilen, Verifikation, Kategoriewerte
- [ ] 49. Test-Lizenz/`TEST-…`-Key-Risiko + Backend-Retention dokumentieren (Folge-TODO)
- [ ] 50. Zusammenfassung für den Nutzer (Was getan, was übrig, wie verifizieren)

---
**Verifikationsschleife je Durchgang:** nach Fixes immer `dotnet build` + Kern-Tests laufen lassen;
bei Regressionsfehler zurück und Fix nachschärfen, bevor der nächste Durchgang startet.