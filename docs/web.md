# Webové rozhraní (plánovaná funkce)

> Stav: návrh z 26. 12. 2026, nic z toho zatím není naprogramované.

## Proč

Twinfile běží jako kontejner na Proxmoxu a přes prohlížeč zpřístupní soubory na NASu. Kopírování, porovnání a hledání probíhá přímo na serveru, takže data neputují přes počítač uživatele a úloha doběhne i po zavření prohlížeče. Hodí se i pro přístup z mobilu nebo cizího počítače.

Procházení a nahrávání umí i hotové nástroje (na QNAPu File Station). Hlavní přínos je proto porovnání a synchronizace složek na serveru.

## Architektura

    Twinfile.Core     společné jádro (beze změny UI)
    Twinfile          desktop (Avalonia)
    Twinfile.Web      Blazor Server, Docker

UI se píše znovu, protože seznamy, prohlížeč a porovnání jsou v desktopu vlastní prvky Avalonie. Ve stejné serverové aplikaci by mohlo běžet i MCP se stejným přihlášením a omezením složek (zatím nerozhodnuto).

## Přihlášení a bezpečnost

- [ ] Přihlašovací obrazovka před aplikací: OIDC přes Authly, publikace přes Traefik
- [ ] Přihlášení vyžaduje i samotná aplikace, aby nešla obejít přímo přes IP a port
- [ ] Přístup jen do vyjmenovaných složek, včetně kontroly `..` a symbolických odkazů
- [ ] Výchozí režim jen pro čtení, běh pod neprivilegovaným účtem
- [ ] Samostatný účet na NASu; zálohy Proxmoxu nepřipojovat, nebo jen pro čtení
- [ ] Žádný terminál ani příkazová řádka
- [ ] Vlastní koš, mazání přes síťové připojení bývá nevratné
- [ ] Zpočátku přístup jen z domácí sítě nebo přes WireGuard
- [ ] V Traefiku upravit rate limit a timeouty pro velké uploady

## Drag and drop (povinné)

- [ ] Mezi panely a na konkrétní složku; přenos proběhne na serveru
- [ ] Z počítače na web: soubory i celé složky, nahrávání po částech přes HTTP mimo Blazor, s navázáním po výpadku
- [ ] Z webu do počítače: prohlížeče spolehlivě umí nejvýš jeden soubor (Chrome, Edge), pro víc souborů a složky tlačítko „Stáhnout jako ZIP“

### Desktop

| Přetažení | Stav ve verzi 0.7.0 |
|---|---|
| mezi panely, i na konkrétní složku | v kódu je, se `Shift` přesouvá |
| z Průzkumníka do Twinfile | v kódu je, vždy kopíruje |
| z místní složky do Průzkumníka | v kódu je |
| ze SFTP, S3 nebo archivu do Průzkumníka | chybí, přenese se jen text s cestou |

- [ ] Ověřit na Windows, co už v kódu je
- [ ] Doplnit přetažení ze vzdálených úložišť a archivů do Průzkumníka

## Postup

1. Ověřit desktop na Windows a doplnit testy jádra, hlavně kopírování a mazání.
2. Web jen pro čtení: přihlášení, procházení, náhled, stahování, porovnání dvou složek.
3. Zápis: nahrávání, kopírování, přesun, mazání do koše, drag and drop.
