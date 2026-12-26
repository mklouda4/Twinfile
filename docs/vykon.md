# Výkon

Měřeno 26. 12. 2026 na verzi 0.8.0 v malém cloudovém stroji s Linuxem (2 jádra). Data byla z velké části v mezipaměti, takže jde hlavně o rychlost programu, ne disku. Na Windows ani proti Total Commanderu zatím neměřeno.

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
