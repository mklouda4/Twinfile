# Podpis aplikace

Windows se zapnutou zásadou `ValidateAdminCodeSignatures` spustí jako správce jen programy s platným podpisem, kterému počítač důvěřuje. Bez podpisu se navíc u stažených programů ukazuje varování SmartScreen.

## Sestavení s podpisem

Certifikát musí být v úložišti Windows (`Cert:\CurrentUser\My` nebo `Cert:\LocalMachine\My`) i se soukromým klíčem. Otisky vypíše:

```powershell
Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -CodeSigningCert
```

Podepsaný program pak sestaví:

```powershell
./publish.ps1 -Thumbprint <otisk>
```

Skript skončí chybou, když podpis není platný nebo nemá časové razítko. Podepisuje se `Twinfile.exe`, web a s `-Installer` i instalátor; knihovny uvnitř se zvlášť nepodepisují.

## Odkud certifikát

- **Firemní certifikační autorita:** pro počítače ve firmě. IT vydá certifikát pro podpis kódu a případně ho přidá mezi důvěryhodné vydavatele.
- **Certum Open Source:** pro veřejný nekomerční projekt jednotlivce.
- **SignPath Foundation:** zdarma pro schválené open-source projekty, jako vydavatel je uvedená nadace.
- **Azure Artifact Signing:** předplatné; v EU jen pro firmy.
- **Běžný OV certifikát** od veřejné autority: i pro komerční použití.

Certifikát ani heslo k němu do repozitáře nepatří.
