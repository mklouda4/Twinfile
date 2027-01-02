# Webové rozhraní

> Stav k 2. 1. 2027: v `src/Twinfile.Web` je jeden správce souborů pro vlastní počítač i pro server. Na serveru otevírá jen servery, které si v něm přidáš. Přihlášení přes Authly a běh v Dockeru jsou vyzkoušené s předchozí verzí, připojení ke skutečnému NASu zatím ne.

## Na vlastním počítači

    ./web.ps1               # ze zdrojových kódů, nejdřív se sestaví
    "Twinfile Web.cmd"      # vydaná verze z publish.ps1, .NET není potřeba

Otevře v prohlížeči správce se dvěma panely: disky, síťová sdílení (`\\server\sdílení`) i archivy jako složky, kopírování, přesun, mazání do koše, přejmenování, nová složka, náhled a stažení souboru nebo více položek jako ZIP. Disky a oblíbená místa jsou pod tlačítkem „Disky“ v adresním řádku. Klávesy jsou stejné jako v desktopu. Kopírování běží v programu, takže doběhne i po zavření stránky, ne ale po ukončení `web.ps1`.

- Nahrávání: soubory i složky přetažením do panelu nebo na konkrétní složku, případně tlačítky nahoře. Nahrává stránka, takže ji do konce nezavírej; po přerušení se rozepsaný soubor zahodí a musí se nahrát znovu.
- Strom složek (`Ctrl+B`) se rozbaluje jen ručně, klik otevře složku v aktivním panelu.
- Porovnání složek (`Ctrl+D`) ukáže u každého souboru, co se s ním stane, a provede to až po potvrzení. Porovnání souborů (`Ctrl+Shift+D`) vezme dva označené, jinak soubor pod kurzorem a stejnojmenný v druhém panelu. Texty porovná po řádcích do 20 MB, u ostatních najde první rozdíl.
- Skryté soubory (`Ctrl+H`) se standardně neukazují ani neporovnávají, stejně jako v desktopu.
- Vlastní rychlý přístup: špendlík v adresním řádku, pravé tlačítko na složce nebo „…“ ve stromu připne složku do Rychlého přístupu či vlastní sekce.
- Servery SFTP, FTPS, FTP, SMB a S3 se přidávají ve stromu u skupiny Servery. Cesta na serveru se píše `Jméno|/složka`, sdílená složka se otevírá přímo jako `\\server\sdílení`. U SFTP se při prvním připojení potvrzuje otisk klíče, u FTPS otisk certifikátu, když za něj neručí známá autorita. Uložená hesla šifruje Windows pro aktuální účet a do prohlížeče se neposílají.
- Git: v repozitáři na místním disku nebo sdílení je dole v panelu větev a počet změn, v seznamu značky u změněných souborů. Kliknutí (`Ctrl+Shift+G`) nabídne přepnutí větve, fetch, pull, push a odložení změn. Okno Gitu má záložky Změny (rozdíl, commit s výběrem souborů, zahození do koše), Historie (graf větví a detail commitu) a Větve (založení, sloučení, rebase, smazání). Hesla web nezná; push a pull používají přihlášení uložené v Gitu.
- Rebase při konfliktu zůstane rozdělaný: uprav soubory označené jako konflikt a v nabídce Gitu dej Pokračovat v rebase, nebo ho zruš.
- Příkazová řádka (`Ctrl+G`) spouští příkazy ve složce aktivního panelu přes cmd, Windows PowerShell nebo PowerShell 7. `cd` přepne složku v panelu, `cls` smaže výstup, šipky listují v historii, `Ctrl+C` příkaz zastaví a `Ctrl+Enter` v seznamu vloží jméno souboru. Programy, které se na něco ptají, spusť přes `Shift+Enter` v samostatném okně.
- Příkaz žije se stránkou: jejím zavřením nebo načtením znovu skončí, prohlížeč se předtím zeptá. Okno ze `Shift+Enter` běží dál.
- Kliknutí na složku v cestě ji otevře, kliknutí vedle ní nebo na poslední část cestu upraví.
- Server odpojí tlačítko vedle cesty nebo Odpojit v nabídce serveru; panely se vrátí do domovské složky. Když se serverem zrovna něco pracuje, web se nejdřív zeptá. Zavření stránky v prohlížeči server neodpojí.
- Připnuté složky, sekce a servery z desktopu jsou vidět i tady, ale upravují se v desktopu. Co přidáš na webu, je v `%APPDATA%\Twinfile\web.json` a desktop to neukazuje.
- Jazyk (čeština, angličtina) se přepíná vpravo nahoře a pamatuje si ho prohlížeč.

- Web smí všechno, co účet, pod kterým běží. Pustí jen toho, kdo přijde z téhož počítače a má klíč z vypsané adresy. Klíč platí do ukončení webu, takže se k souborům nedostanou ani ostatní přihlášení na témže počítači.
- Web má vlastní jméno `twinfile-….localhost`, které vede jen na tento počítač a zůstává stejné. Na `localhost` by prohlížeč posílal přihlašovací cookie i programům na jiných portech, proto tam web neodpovídá.
- Měnit něco jde jen s vlastní hlavičkou `X-Twinfile`, kterou cizí stránka v prohlížeči nepřidá.
- Smazat natrvalo jde jen po výslovném potvrzení. Koš mají jen pevné disky.
- Cesta dovnitř archivu se píše `D:\a.zip|/složka`.
- Chybí: výpis sdílení na samotném `\\server`, štítky a terminál. SFTP a FTP zatím nejsou vyzkoušené proti skutečnému serveru.

### Instalace jako aplikace (PWA)

V Chrome a Edge ji nabídne ikona v adresním řádku, na iPhonu Sdílet a Přidat na plochu. Twinfile pak má vlastní okno a ikonu.

- Bez běžícího webu aplikace jen oznámí, že neběží. V prohlížeči se ukládá jen tahle stránka a její vzhled, žádné soubory ani výpisy složek.
- Aplikaci jde nainstalovat jen z `localhost` nebo z adresy `https`.
- Přihlášení platí do ukončení webu, nejdéle 30 dní, i po zavření prohlížeče. Po restartu webu ho jednou otevři zástupcem Twinfile Web (nebo adresou s klíčem), pak funguje i nainstalovaná aplikace.
- S jiným portem nebo jménem jde o jinou aplikaci, instaluj ji proto z adresy, kterou budeš používat.

### Spouštění po přihlášení

    ./web.ps1 -Install -WhatIf    # jen vypíše, co by se stalo
    ./web.ps1 -Install
    ./web.ps1 -Uninstall

Jde jen z vydané verze (`publish.ps1`), spouští se ve složce, kde má zůstat. Přidá úlohu do Plánovače, která web po přihlášení spustí na pozadí pod stejným účtem a bez práv správce, a do nabídky Start zástupce Twinfile Web. Služba Windows to není schválně: neviděla by připojené disky ani uložená hesla.

- Klíč pak zůstává stejný i po restartu. Leží v `%APPDATA%\Twinfile\web.key` zašifrovaný pro účet Windows; `-Uninstall` ho smaže. V cookie není: ta platí jen do ukončení webu, po restartu ho proto znovu otevři zástupcem.
- Zástupce klíč neobsahuje a otevře web, jen když na portu opravdu běží Twinfile.
- Když web na pozadí nenaběhne, důvod je v `%APPDATA%\Twinfile\web.log`.
- Instalátor při aktualizaci web na pozadí sám zastaví a zase spustí. Při ruční výměně souborů nejdřív spusť `-Uninstall`, jinak jsou zamčené.

Přístup k diskům počítače, příkazová řádka a Git se zapnou jen v prostředí Development s `LocalOnly=true`. Na serveru nejsou vůbec dostupné.

## Na serveru

Stejný správce jako na vlastním počítači: strom, dva panely, nahrávání, kopírování, přesun, přejmenování, náhled, stažení a porovnání. Liší se v tomhle:

- Otevře jen servery přidané ve stromu u skupiny Servery: SFTP, FTPS, FTP a S3. Na hostiteli ani v kontejneru se kvůli nim nic nepřipojuje a nová složka na serveru je vidět hned.
- Na disk kontejneru se odsud dostat nedá. Proto tu není SMB (to potřebuje Windows) ani přihlášení souborem s klíčem.
- Přidané servery jsou společné pro všechny, kdo mají požadovanou roli. Co smějí číst a zapisovat, určují práva účtu, kterým se web k serveru přihlašuje.
- Uložená hesla jsou zašifrovaná klíčem ze svazku `/keys`, do prohlížeče se neposílají. Kdo má oba svazky, hesla si přečte. Bez klíčů se web na heslo znovu zeptá.
- Smazání na serveru je natrvalo, koš tam není.
- Kdo co stáhl, nahrál, změnil nebo smazal, je v logu kontejneru.
- Přenos mezi dvěma servery i v rámci jednoho jde přes kontejner. Stahování z FTP nejde po přerušení navázat.

### Nastavení

| Proměnná prostředí | Význam |
|---|---|
| `Authly__Authority` | adresa Authly přesně včetně koncového lomítka |
| `Authly__ClientId`, `Authly__ClientSecret` | klient z Authly; tajemství nepatří do repozitáře |
| `Authly__Role` | požadovaná role, výchozí je `admin` |
| `DataDirectory` | kde jsou přidané servery a připnuté složky, v kontejneru `/settings` |
| `Proxy__Networks__0` | síť, ze které přistupuje Traefik, třeba `172.18.0.0/16`; jen té se věří hlavičky `X-Forwarded-*` |

V Authly se založí klient typu Confidential se zapnutým PKCE a návratovou adresou `https://<adresa>/signin-oidc`. Bez nastaveného přihlášení se web nespustí.

    docker build -f src/Twinfile.Web/Dockerfile -t twinfile-web .

Hotový obraz `ghcr.io/mklouda4/twinfile` vydává `release.yml` s každou verzí. Stack pro Portainer je v `docker-compose.portainer.yml`, vlastní adresy a tajemství se zadávají jen v Portaineru.

Kontejner poslouchá na portu 8080. Svazek `/keys` drží klíče k přihlašovací cookie a uloženým heslům, `/settings` přidané servery.

## Proč

Twinfile běží jako kontejner na Proxmoxu a přes prohlížeč zpřístupní soubory na NASu. Kopírování, porovnání a hledání probíhá přímo na serveru, takže data neputují přes počítač uživatele a úloha doběhne i po zavření prohlížeče. Hodí se i pro přístup z mobilu nebo cizího počítače.

Procházení a nahrávání umí i hotové nástroje (na QNAPu File Station). Hlavní přínos je proto porovnání a synchronizace složek na serveru.

## Architektura

    Twinfile.Core     společné jádro (beze změny UI)
    Twinfile          desktop (Avalonia)
    Twinfile.Web      Blazor vykreslený na serveru, Docker

UI se píše znovu, protože seznamy, prohlížeč a porovnání jsou v desktopu vlastní prvky Avalonie. Ve stejné serverové aplikaci by mohlo běžet i MCP se stejným přihlášením a omezením složek (zatím nerozhodnuto).

## Přihlášení a bezpečnost

- [x] Publikace přes Traefik
- [x] Přihlášení přes Authly (OIDC) vyžaduje samotná aplikace, aby nešla obejít přímo přes IP a port
- [x] Přístup jen k přidaným serverům, ne na disk kontejneru
- [x] Běh pod neprivilegovaným účtem
- [ ] Samostatný účet na NASu; zálohy Proxmoxu nepřipojovat, nebo jen pro čtení
- [x] Žádný terminál ani příkazová řádka
- [ ] Vlastní koš, mazání přes síťové připojení bývá nevratné
- [ ] Zpočátku přístup jen z domácí sítě nebo přes WireGuard
- [ ] V Traefiku upravit rate limit a timeouty pro velké uploady

## Drag and drop (povinné)

- [x] Mezi panely a na konkrétní složku; přenos proběhne na serveru
- [x] Z počítače na web: soubory i celé složky
- [ ] Nahrávání po částech s navázáním po výpadku
- [ ] Z webu do počítače: prohlížeče spolehlivě umí nejvýš jeden soubor (Chrome, Edge), pro víc souborů a složky tlačítko „Stáhnout jako ZIP“

### Desktop

| Přetažení | Stav ve verzi 0.12.0 |
|---|---|
| mezi panely, i na konkrétní složku | v kódu je, se `Shift` přesouvá |
| z Průzkumníka do Twinfile | v kódu je, vždy kopíruje |
| z místní složky do Průzkumníka | v kódu je |
| ze SFTP, S3 nebo archivu do Průzkumníka | je, soubory se připraví až po puštění; ze skutečného serveru nevyzkoušeno |

- [ ] Ověřit na Windows, co už v kódu je
- [x] Doplnit přetažení ze vzdálených úložišť a archivů do Průzkumníka

## Postup

1. Hotovo: testy jádra, hlavně kopírování a mazání.
2. Hotovo: přihlášení, procházení, náhled, stahování a porovnání na serveru.
3. Hotovo, čeká na vyzkoušení na skutečném NASu: zápis na serveru a synchronizace složek přes přidané servery.
