# Twinfile místo Průzkumníka

Zapíná se v **Nastavení → Obecné → Používat Twinfile místo Průzkumníka**. Volba se ukazuje jen na Windows.

- Složky, disky a `Win+E` se otevřou v Twinfile. Další složky přibývají jako záložky v běžícím okně.
- Windows 11 26H2 nastavení pro `Win+E` přeskakuje a otevírá Průzkumníka. Twinfile proto zkratku zachytává sám, ale jen když běží. Když je v popředí program spuštěný jako správce, otevře se dál Průzkumník.
- Plocha, hlavní panel, okna Otevřít/Uložit a obvykle i „Zobrazit ve složce“ z jiných programů zůstanou Průzkumníkovi.
- Zapisuje se jen do registru přihlášeného uživatele (`HKCU`), práva správce nejsou potřeba. Původní hodnoty se odloží a při vypnutí vrátí.

Windows si pamatuje přesnou cestu k `Twinfile.exe`. Volbu proto zapínej až z trvalé složky, ne z `bin` nebo Stažených souborů. Po přesunu složky stačí Twinfile jednou spustit z nového místa a cesta se opraví.

Odinstalace z Nastavení Windows Průzkumníka vrátí sama. **Před smazáním přenosné verze volbu vypni**, nebo spusť:

    Twinfile.exe --restore-explorer

## Když se složky neotevírají a Twinfile už není

V příkazovém řádku (`cmd`):

```bat
reg delete "HKCU\Software\Classes\Directory\shell" /ve /f
reg delete "HKCU\Software\Classes\Drive\shell" /ve /f
reg delete "HKCU\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}" /f
```

Vrátí se tím výchozí Průzkumník Windows, i kdyby byl předtím nastavený jiný správce.
