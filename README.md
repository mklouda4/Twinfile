# Twinfile

Správce souborů se dvěma panely po vzoru Total Commanderu a Průzkumníka, jako program pro Windows i v prohlížeči. Je napsaný v C# (.NET 10), desktop v Avalonii 12 a web v Blazoru.

![Rozložení Commander se dvěma panely](docs/obrazky/commander.png)

## Co umí

- **Dvě rozložení:** Commander (dva panely) a Explorer, přepínají se `Ctrl+L`. K tomu záložky a boční panel s připnutými složkami, vlastními sekcemi, disky a servery.
- **Archivy jako složky:** ZIP, JAR, NUPKG, TAR, TAR.GZ, TGZ, 7Z a RAR.
- **Vzdálená úložiště:** SFTP, FTPS, FTP, SMB a S3. `F4` otevře soubor ze serveru v editoru a po každém uložení ho nahraje zpět. Odpojí se tlačítkem Odpojit nebo zavřením poslední záložky serveru.
- **Přetažení do Průzkumníka:** i přímo z archivu nebo ze serveru, soubory se připraví až po puštění.
- **Porovnání složek:** podle obsahu i data, s hromadným kopírováním a mazáním rozdílů.
- **Porovnání souborů:** po řádcích, volitelně bez ohledu na mezery.
- **Prohlížeč velkých souborů:** text i šestnáctkové zobrazení, volba kódování, hledání.
- **Hledání souborů:** podle názvu i obsahu.
- **Git:** stav souborů v repozitáři. Kliknutí na větev dole nabídne přepnutí a založení větve, fetch, pull, push, odložení změn, commit s výběrem souborů, zahození změn, sloučení, rebase a smazání větve a historii s grafem větví a detailem commitu.
- **Štítky:** barevné označení souborů.
- **Velikost složek:** na pevném disku se dopočítají samy na pozadí, vypnout to jde v Nastavení. Jinde stačí složku označit (mezerník, Insert, Ctrl+klik).
- **Příkazová řádka a terminál** přímo v okně, ve složce na SFTP i terminál na serveru.
- **Vlastní skripty:** PowerShell a cmd v sekcích, spustí se v otevřené složce z nabídky pravého tlačítka nebo `Ctrl+Shift+S`.
- **Náhrada Průzkumníka:** složky, disky a `Win+E` se můžou otevírat v Twinfile, [návod](docs/windows.md).
- **Nastavení:** čeština a angličtina, 6 barevných motivů, vlastní program pro úpravy a vlastní zkratky.

## Ukázky

**Porovnání složek**

![Porovnání složek](docs/obrazky/porovnani-slozek.png)

**Porovnání souborů**

![Porovnání souborů](docs/obrazky/porovnani-souboru.png)

**Rozložení Explorer v tmavém motivu**

![Rozložení Explorer v tmavém motivu](docs/obrazky/explorer-tmavy.png)

**Historie Gitu s grafem větví**

![Historie Gitu](docs/obrazky/git.png)

**Terminál v okně**

![Terminál](docs/obrazky/terminal.png)

**Web ve světlém a tmavém režimu**

![Web ve světlém režimu](docs/obrazky/web.jpg)

![Web v tmavém režimu](docs/obrazky/web-tmavy.jpg)

**Porovnání složek na webu**

![Porovnání složek na webu](docs/obrazky/web-porovnani.jpg)

## Instalace

Ke stažení v [Releases](https://github.com/mklouda4/Twinfile/releases/latest), jen pro 64bitové Windows 10 a 11:

- **`Twinfile-setup.exe`** nainstaluje Twinfile a volitelně i web. Práva správce nepotřebuje, instaluje jen pro přihlášeného uživatele. Na novou verzi upozorní sám a po kliknutí ji nainstaluje, nastavení zůstane. V Nastavení → Obecné jde zapnout, aby se aktualizoval sám ve zvolený čas. Kontrolu jde vypnout v Nastavení → Obecné. Odinstaluje se v Nastavení Windows a vrátí přitom Průzkumníka, pokud ho Twinfile nahrazoval.
- **`Twinfile.exe`** je přenosná verze: jediný soubor, který stačí spustit.
- **`Twinfile-web-….zip`** je samotný web.

Programy zatím nejsou podepsané, Windows proto po stažení můžou zobrazit varování SmartScreen.

## Spuštění ze zdrojových kódů

Je potřeba [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/mklouda4/Twinfile.git
cd Twinfile
dotnet run --project src/Twinfile
```

Jako parametr jde předat složku. Když už Twinfile běží, otevře se v něm jako nová záložka:

```powershell
dotnet run --project src/Twinfile -- D:\PersonalProjects
```

## Sestavení pro Windows

```powershell
./publish.ps1
```

Ve složce `publish` vznikne `Twinfile.exe` a vedle něj web: složka `web`, `web.ps1` a `Twinfile Web.cmd`, kterým se spouští. Celý obsah jde zkopírovat kamkoli, .NET na cílovém počítači být nemusí. Samotný desktop stačí jako jediný soubor `Twinfile.exe`.

- `-Only Desktop` nebo `-Only Web` sestaví jen jednu část.
- `-Installer` přidá `Twinfile-setup.exe`. Potřebuje [Inno Setup 6](https://jrsoftware.org/isdl.php); hotový instalátor vyzkouší `./installer/test.ps1`.
- `-Thumbprint` programy zároveň podepíše, viz [docs/podpis.md](docs/podpis.md).

## Webové rozhraní

`Twinfile Web.cmd` (nebo `./web.ps1`) otevře v prohlížeči správce souborů se dvěma panely nad celým počítačem, síťovými sdíleními i servery SFTP, FTP a S3. Má strom s připnutými složkami, nahrávání, stahování a porovnání složek i souborů. Dostane se k němu jen ten, kdo ho spustil. `./web.ps1 -Install` ve vydané verzi ho spouští na pozadí po přihlášení. Na serveru běží stejný správce v Dockeru s přihlášením, ale jen nad servery SFTP, FTP a S3, které si v něm přidáš. Nastavení a zabezpečení popisuje [docs/web.md](docs/web.md).

## Výchozí zkratky

| Zkratka | Akce |
|---|---|
| `F2` | Přejmenovat |
| `F3` / `F4` | Zobrazit / upravit |
| `F5` / `F6` | Kopírovat / přesunout |
| `F7` / `F8` | Nová složka / smazat |
| `F9` | Terminál |
| `Ctrl+Shift+G` | Git: větve, commit, odeslání |
| `Alt+F5` | Sbalit do ZIP |
| `Alt+F7` | Hledat soubory |
| `Ctrl+D` / `Ctrl+Shift+D` | Porovnat složky / soubory |
| `Ctrl+N` | Připojit server |
| `Ctrl+Shift+F` | Odpojit server a zavřít jeho záložky |
| `Ctrl+S` | Filtrovat seznam |
| `Ctrl+T` / `Ctrl+W` | Nová / zavřít záložku |
| `Ctrl+L` | Přepnout rozložení |
| `Ctrl+B` | Boční panel |
| `Ctrl+H` | Skryté soubory |
| `Ctrl+,` | Nastavení |

Zkratky jdou změnit v Nastavení.

## Struktura

| Složka | Obsah |
|---|---|
| `src/Twinfile.Core` | souborové systémy, kopírování, porovnání, hledání, Git, štítky, překlady |
| `src/Twinfile` | okna, ovládací prvky a view modely |
| `src/Twinfile.Web` | webové rozhraní |
| `tests/Twinfile.Core.Tests` | testy jádra: kopírování, přesun, mazání, ZIP, synchronizace |
| `tests/Twinfile.App.Tests` | testy aplikace |
| `tests/Twinfile.Web.Tests` | testy webu: přihlášení, servery a práce se soubory; všechny testy spouští `dotnet test` |

Nastavení a štítky se ukládají do `%APPDATA%\Twinfile`, nebo do složky z proměnné prostředí `TWINFILE_DATA`. Hesla k serverům jdou uložit jen na Windows a šifrují se pro aktuální účet (DPAPI).

České texty jsou přímo v kódu (`L.T("…")`, v XAML `{s:T '…'}`), anglický překlad je v `src/Twinfile.Core/Languages/en.json`.

## Plánováno

- Vyzkoušet připojení [webu na serveru](docs/web.md) ke skutečnému NASu, koš na serverech a navazování přerušeného nahrávání

## Stav

Vydané verze jsou v [Releases](https://github.com/mklouda4/Twinfile/releases), co je v nich nového ukazuje Nastavení → Co je nového. Zdrojový kód verze 0.7.0 byl 26. 12. 2026 obnoven dekompilací z publishe, protože původní repozitář se ztratil. Proto v něm chybí původní komentáře a historie Gitu.

## Licence

[MIT](LICENSE)
