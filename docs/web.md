# Webové rozhraní

> Stav k 26. 12. 2026: část jen pro čtení je hotová v `src/Twinfile.Web`, zatím nikde nenasazená. Přihlášení proti skutečnému Authly a sestavení v Dockeru nejsou vyzkoušené.

## Nastavení

| Proměnná prostředí | Význam |
|---|---|
| `Folders__0__Name`, `Folders__0__Path` | jméno a úplná cesta povolené složky, další mají číslo 1, 2… |
| `Authly__Authority` | adresa Authly přesně včetně koncového lomítka |
| `Authly__ClientId`, `Authly__ClientSecret` | klient z Authly; tajemství nepatří do repozitáře |
| `Authly__Role` | požadovaná role, výchozí je `admin` |
| `Proxy__Networks__0` | síť, ze které přistupuje Traefik, třeba `172.18.0.0/16`; jen té se věří hlavičky `X-Forwarded-*` |

V Authly se založí klient typu Confidential se zapnutým PKCE a návratovou adresou `https://<adresa>/signin-oidc`. Bez nastaveného přihlášení se web nespustí.

    docker build -f src/Twinfile.Web/Dockerfile -t twinfile-web .

Kontejner poslouchá na portu 8080. Složky se připojují jen pro čtení (`:ro`) a svazek `/keys` drží klíče k přihlašovací cookie.

Vyzkoušení na vlastním počítači bez přihlášení, přístupné jen z něj:

    dotnet run --project src/Twinfile.Web -- --environment Development --LocalOnly true --Folders:0:Name Data --Folders:0:Path D:\Data

## Proč

Twinfile běží jako kontejner na Proxmoxu a přes prohlížeč zpřístupní soubory na NASu. Kopírování, porovnání a hledání probíhá přímo na serveru, takže data neputují přes počítač uživatele a úloha doběhne i po zavření prohlížeče. Hodí se i pro přístup z mobilu nebo cizího počítače.

Procházení a nahrávání umí i hotové nástroje (na QNAPu File Station). Hlavní přínos je proto porovnání a synchronizace složek na serveru.

## Architektura

    Twinfile.Core     společné jádro (beze změny UI)
    Twinfile          desktop (Avalonia)
    Twinfile.Web      Blazor vykreslený na serveru, Docker

UI se píše znovu, protože seznamy, prohlížeč a porovnání jsou v desktopu vlastní prvky Avalonie. Ve stejné serverové aplikaci by mohlo běžet i MCP se stejným přihlášením a omezením složek (zatím nerozhodnuto).

## Přihlášení a bezpečnost

- [ ] Publikace přes Traefik
- [x] Přihlášení přes Authly (OIDC) vyžaduje samotná aplikace, aby nešla obejít přímo přes IP a port
- [x] Přístup jen do vyjmenovaných složek, včetně kontroly `..` a symbolických odkazů
- [x] Režim jen pro čtení, běh pod neprivilegovaným účtem
- [ ] Samostatný účet na NASu; zálohy Proxmoxu nepřipojovat, nebo jen pro čtení
- [x] Žádný terminál ani příkazová řádka
- [ ] Vlastní koš, mazání přes síťové připojení bývá nevratné
- [ ] Zpočátku přístup jen z domácí sítě nebo přes WireGuard
- [ ] V Traefiku upravit rate limit a timeouty pro velké uploady

## Drag and drop (povinné)

- [ ] Mezi panely a na konkrétní složku; přenos proběhne na serveru
- [ ] Z počítače na web: soubory i celé složky, nahrávání po částech přes HTTP mimo Blazor, s navázáním po výpadku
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
2. Hotovo, čeká na nasazení: web jen pro čtení: přihlášení, procházení, náhled, stahování, porovnání dvou složek.
3. Zápis: nahrávání, kopírování, přesun, mazání do koše, drag and drop.
