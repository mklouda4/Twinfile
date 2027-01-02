# Twinfile

Vlastní správce souborů (Avalonia 12, .NET 10) po vzoru Total Commanderu a Průzkumníka. Dříve se jmenoval MjFiles.
S uživatelem komunikuj česky.

## Původ kódu
Zdrojáky byly 26. 12. 2026 obnoveny dekompilací z publishe `Twinfile-win-x64.zip` (verze 0.7.0), protože původní repozitář se ztratil.
- Chybí původní komentáře, historie Gitu a původní testy (vše v `tests/` je nové).
- Názvy, `goto` a varování z dekompilace už jsou uklizené, build má být bez varování. Kde ještě narazíš na generický název, přejmenuj ho.
- `.axaml` soubory jsou zrekonstruované ze zkompilovaného XAML.
- Pozor na pořadí statických inicializátorů (viz `ColorTheme.Current`).

## Struktura
- `src/Twinfile.Core` – souborové systémy (lokální, ZIP, TAR, SFTP, FTP/FTPS, SMB, S3), kopírování, porovnání, Git, štítky, jazyky
- `src/Twinfile.Web` – Blazor vykreslený na serveru bez trvalého spojení. Správce v `Explorer/` je společný, místa mu dává `Places`. Na serveru (`ServerPlaces`) otevře jen přidané servery, nikdy disk kontejneru: nesmí tam projít SMB (to je `LocalFileSystem`) ani cesta k souboru s klíčem. Hesla k serverům šifruje `Passwords` (Windows, na serveru klíč z `/keys`). Disky, příkazová řádka a Git (`LocalPlaces`) se zapínají jen s `LocalOnly` v Development (klíč a vlastní jméno `….localhost` z `web.ps1`); na serveru se nesmí dát zapnout. Skripty jsou moduly ve `wwwroot/js` (`ui.js` společné), texty v nich `t("…")` se stejným `en.json`; chybějící překlad hlídá test. UI stojí na DesignSystem (`wwwroot/css/ds` needitovat).
- `src/Twinfile` – UI: `Views`, `Controls`, `ViewModels`, `Services`

Texty v UI jsou česky přímo v kódu (`L.T("…")`, v XAML `{s:T '…'}`), anglický překlad je v `src/Twinfile.Core/Languages/en.json`.

- Aplikace běží jen jednou (`SingleInstance`), další spuštění předá složku přes pojmenovanou rouru.
- Terminál na serveru (`SshShell`, `SshPty`) má vlastní spojení se stejným přihlášením jako SFTP. `AttachConnection` jde volat až po `TemplateApplied`.
- Kopírování na místním disku dělá Windows (`NativeCopy`), malé soubory jdou souběžně. Dotaz na konflikt smí být otevřený jen jeden. Dvě spojení na totéž úložiště pozná podle `StorageId`; `Id` neměnit, jsou podle něj uložené štítky. Kopie do stejné složky (`CopyEngine.DuplicatesAsync`) se dělá až po potvrzení v UI.
- Velikost složky (`FolderSize`) se na pevném disku počítá sama na pozadí (`TabVm.Measure`, na webu `measureFolders` v `js/explorer.js`), jen ve viditelné záložce; vypíná se `Settings.FolderSizes` a web se řídí stejnou volbou. Na síti, v archivu a po vypnutí až po označení. Na serveru by to byl výpis každé podsložky, tam ji ukážou jen Vlastnosti na desktopu.
- Vlastní skripty (`ScriptLibrary`, `ScriptsWindow`) jsou soubory ve složce `scripts` v nastavení: podsložka je sekce, přípona určuje shell (`.pwsh.ps1` je PowerShell 7). Spouští je `Shell.BuildScript`, názvy souborů jdou jen jako parametry. Okno se záměrně na nic neptá, nepovolené znaky v názvu nahradí. S vypnutou příkazovou řádkou se kvůli výstupu ukáže `CommandBar` bez ní (`ShowCommandBar`).
- Menu Windows je v nabídce jako podnabídka (`MainWindow.Shell.cs`, `WindowsShell.ReadMenuAsync`): čte se až po najetí a na vlastním vlákně, protože sestavení trvá i přes půl sekundy. Vybraná položka se hledá podle textu v čerstvě sestaveném menu. Položky, které si programy kreslí samy, jsou jen v původním menu (Shift + pravé tlačítko).
- Proměnná `TWINFILE_DATA` spustí samostatnou instanci s vlastním nastavením, hodí se pro měření a zkoušky.
- SSH.NET v zadané cestě rozbalí odkazy, takže `DeleteFileAsync` i `RenameFileAsync` zasáhnou cíl odkazu. Odkaz se proto maže a přejmenovává přes položku z výpisu složky (`SftpFileSystem.FindListedAsync`).
- Server se odpojí, když ho nikdo nepoužívá (`MainWindow.ReleaseServersAsync`, na webu tlačítkem přes `Servers.DisconnectAsync`). Každá nová úloha proto musí v `JobList.RunAsync` / `Jobs.Start` uvést souborové systémy, se kterými pracuje, a okno nad složkou `IServerWindow`.
- FTP: jedno spojení zvládne jednu věc, proto `FtpPool` (nejvýš 4, omezení serveru se přizpůsobí). Spojení po přerušeném přenosu se zahazuje. FTPS nikdy nespadne na nešifrované. Smazání zkouší `DELE` i na složku, protože MLSD neprozradí odkaz. V testech server zastupuje `FakeFtp`.
- `RemoteEdit` přepisuje soubor na SFTP přímo (`OverwriteAsync`), aby zůstala práva, vlastník i odkaz.
- Web nastavení desktopu (`settings.json`) jen čte, vlastní připnutí, sekce a servery má v `web.json` (`Explorer/Sidebar.cs`). Připojení drží `Explorer/Servers.cs`, cesta na serveru je `Jméno|/složka`; S3 v testech zastupuje `FakeS3`.
- `GitClient.StatusAsync` drží otevřenou cestu, git jinak na připojeném disku vrací skutečné umístění a značky v seznamu chybí.
- Git na webu (`Explorer/GitApi.cs`, `js/git.js`): prohlížeč posílá jen jména, větve a změny se vždy dohledají v repozitáři. `ContinueRebaseAsync` přidá všechny sledované změny, ale odmítne soubor se značkami konfliktu.
- Příkazová řádka na webu (`Explorer/ShellApi.cs`, `js/shell.js`) posílá výstup v odpovědi, přerušení odpovědi příkaz ukončí. Klíč a adresu webu z prostředí maže `ForgetOwnEnvironment`, aby je spuštěné programy nezdědily.
- PWA: `wwwroot/sw.js` ukládá jen náhradní stránku a její styly, nikdy obsah z disku. Při změně `FILES` zvyš číslo v `CACHE`.
- `ExplorerReplacement` zapisuje do registru jen přes `IRegistryValues`, ať jde testovat bez Windows. Windows 11 26H2 příkaz pro Win+E v registru nečtou, proto ho běžící Twinfile zachytává i sám (`WinEHotkey`, rozhodování ve `WinEKeys`); se zavřeným Twinfile tam Win+E otevře Průzkumníka.

## Příkazy
    dotnet build
    dotnet test
    dotnet run --project src/Twinfile
    ./web.ps1                             # správce souborů v prohlížeči na http://localhost:5188
    ./web.ps1 -Install | -Uninstall [-WhatIf]   # jen vydaná verze: spouštění po přihlášení, stálý klíč, zástupce
    ./publish.ps1 [-Only Desktop|Web] [-Installer] [-Thumbprint <otisk>]   # Twinfile.exe a web do publish/, volitelně podepsané

## Nasazení
- Push do `main` spustí `.github/workflows/release.yml`: testy, další číslo verze, sestavení a vydání na GitHubu. Samotné `.md` a `docs/` nic nevydají.
- Číslo počítá `version.ps1` stejně jako ParcelTracker a VERA: `VERSION` (major.minor, zvyšuje se ručně při větší změně) + počet commitů, třetí číslo 0–19, druhé 0–9. V `.csproj` se nemění.
- Předmět a odrážky commitu čte uživatel v Nastavení → Co je nového, piš je pro něj. Vnitřní změna začíná „Úklid…“, „Testy…“, „docs“ nebo „CI“ a v novinkách není.
- Instalátor je `installer/Twinfile.iss` (Inno Setup, bez práv správce). `AppId` se nesmí změnit. Odinstalace volá `Twinfile.exe --uninstall` a na web po přihlášení i náhradu Průzkumníka sáhne, jen když vedou na její složku; vedle může být přenosná verze. Action ho před vydáním zkouší přes `installer/test.ps1`.
- Aktualizace (`Services/Updates.cs`) se nejvýš jednou denně ptá GitHubu na poslední vydání. Stahuje jen z vydání tohohle repozitáře a spustí jen soubor se stejným SHA-256. Instalátor dostane `/SILENT /UPDATE=1`, počká na zavření Twinfile a zase ho otevře. Přenosná verze a Linux jen otevřou stránku vydání. Automatická aktualizace (`Settings.AutoUpdate`, `MainWindow.UpdateAutomaticallyAsync`) je ve výchozím stavu vypnutá; po nastaveném čase čeká, až bude počítač 5 minut nečinný a nebude otevřené další okno, terminál ani soubor ze serveru v editoru.
- Nainstalovaná verze je v `C:\PROGRAMY\Twinfile`, od 1.0.6 z instalátoru. Aktualizuje se spuštěním nového `Twinfile-setup.exe`, soubory v ní ručně neměň.

## Požadavky uživatele
- **Jednoduchost má přednost.** Nepřidávej funkce, které většina lidí nepoužije (hromadné přejmenování zatím ne), ani nastavení, když stačí rozumné výchozí chování. Nový nápad nejdřív navrhni.
- Důvod vzniku: Průzkumník je pomalý, Total Commander zastaralý a placený.
- Hlavní je rychlost i na velkých složkách a náhled velkých souborů jako v TC.
- Přepínatelné rozložení Commander / Explorer; v Commanderu zapínatelný rychlý přístup a strom PC.
- Archivy jako složky, SFTP/FTP/SMB/S3, Git stav, štítky.
- Porovnání složek a souborů jako v TC: podle obsahu, ignorovat datum, i porovnání výběru, hromadné kopírování z porovnání.
- Nastavení: jazyk, program pro F4, téma; vlastní zkratky i pro porovnání; ikony místo popisů nahoře; hledání v souborech.
- Otevřené: jestli přidat MCP.
