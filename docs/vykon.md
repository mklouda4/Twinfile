# Výkon

## Windows, verze 0.12.0

Měřeno 26. 12. 2026 na Windows 11 (i9-11900, SSD, zapnutý Defender). Uvedený je medián ze tří běhů po jednom zahřívacím, u rozbalení a kopie přes Průzkumníka ze dvou.

| Test | Twinfile | Pro srovnání |
|---|---:|---:|
| kopie 10 000 malých souborů (40 MB) | 2,2 s | `robocopy /MT:16` 2,6 s, `robocopy` 7,0 s, Průzkumník 54,6 s |
| kopie souboru 1 GB | 0,29 s | `robocopy /MT:16` 0,27 s, Průzkumník 0,28 s |
| rozbalení ZIPu s 10 000 soubory | 2,7 s | |
| výpis 100 000 souborů, jen jádro | 0,10 s | |
| start s prázdnou složkou | 0,63 s | Total Commander 8.01 0,37 s |
| start se složkou o 100 000 souborech | 0,86 s | Total Commander 8.01 5,7 s |

„Průzkumník“ u kopírování znamená systémovou funkci `SHFileOperation`. Start se měří od spuštění programu do chvíle, kdy se obsah okna přestane měnit.

Do verze 0.11.0 trvala kopie malých souborů 15,2 s, protože šla po jednom a přes dočasné jméno. Teď kopíruje přímo Windows (`CopyFileEx`) a soubory do 16 MB jdou souběžně. Na plotnovém disku, na server a do archivu se kopíruje dál po jednom.

### RustyFiles

[RustyFiles](https://github.com/gelenmedya/rustyfiles) tady spuštěné nebylo, čísla jsou z jejich README a z jiného, rychlejšího počítače (Ryzen 7 9800X3D). Přímo je porovnávat nejde.

- **Kopírování malých souborů:** autoři uvádějí 1,0 s, stejně jako `robocopy /MT:16`. Twinfile je tady proti témuž `robocopy` o něco rychlejší, takže by měl být srovnatelný.
- **Start:** uvádějí 0,18 s s prázdnou složkou a 0,24 s se 100 000 soubory, když program předtím neběžel. V tom je Twinfile nejspíš výrazně pomalejší.
- **Koš:** 20 000 souborů uvádějí za 0,02 s, Windows 2,3 s. Twinfile používá systémovou funkci, takže bude pomalejší.

Měření jde zopakovat bez zásahu do vlastního nastavení, když se Twinfile spustí s proměnnou `TWINFILE_DATA` nastavenou na prázdnou složku.

## Linux, verze 0.8.0

Měřeno 26. 12. 2026 na verzi 0.8.0 v malém cloudovém stroji s Linuxem (2 jádra). Data byla z velké části v mezipaměti, takže jde hlavně o rychlost programu, ne disku.

| Test | Twinfile | Systémový nástroj |
|---|---:|---:|
| start aplikace do zobrazení okna | 0,58 s | |
| 100 000 souborů v panelu (výpis i seřazení) | 0,38 s | |
| výpis 100 000 souborů, jen jádro | 0,17 s | `ls -l` 0,35 s |
| kopie souboru 2 GB | 1,26 s | `cp` 1,04 s |
| kopie 10 000 malých souborů | 0,39 s | `cp -r` 0,15 s |
| porovnání 2 GB souboru podle obsahu | 0,68 s | `cmp` 0,92 s |
| porovnání 2× 10 000 souborů podle obsahu | 0,15 s | `diff -r` 0,07 s |
| otevření 2 GB logu | pod 1 ms | |
| hledání v 2 GB logu | 0,37 s | `grep` 0,38 s |
| totéž bez ohledu na velikost písmen | 1,76 s | |
| hledání textu v 10 000 souborech | 0,26 s | |

Paměť se 100 000 soubory v panelu: asi 230 MB.

Předkompilace (`PublishReadyToRun`) zkrátila start z 1,05 s na 0,58 s, proto je při publish zapnutá.
