# Prova fisica della RC 2.0.2

Sono sufficienti due aggiornamenti, uno per macchina. Scegli una riga soltanto dopo aver verificato di persona versione e copia offerte. Queste installazioni richiedono l’autorizzazione dell’utente.

Su ciascun PC usa `UpdateCenter-v2.0.2-Portable.exe` dalla cartella dei cinque pacchetti della RC. Verifica il suo hash rispetto al `.exe.sha256`, chiudi le altre istanze di Update Center e apri il file verificato. Controlla **v2.0.2** nella Home. Mantieni il profilo esistente, annota `winget --version` e avvia la scansione. Registra rilevati, gestibili e preselezionati. Per la prova deseleziona tutto e seleziona soltanto il pacchetto indicato. Se la versione o la copia è cambiata, registra l’offerta corrente e valuta quella prima di procedere.

## Portatile · 7-Zip EXE

Mantieni WinGet **v1.29.380**. La scansione fisica precedente ha contato 13/28 sulla fase 3. Verifica se adesso **7-Zip 26.02 → 26.06** è selezionabile. Questo prova la scelta dell’EXE x64 quando WinGet offre anche un MSI. Chiudi 7-Zip prima della prova autorizzata.

Esegui queste letture prima e dopo:

```powershell
winget list --id 7zip.7zip --exact --source winget --details
(Get-Item -LiteralPath 'C:\Program Files\7-Zip\7zFM.exe').VersionInfo |
    Select-Object ProductName, CompanyName, ProductVersion
```

L’esito atteso è **26.06** per l’eseguibile principale e nella registrazione WinGet. L’ID locale deve restare `ARP\Machine\X64\7-Zip`, il tipo EXE e la cartella `C:\Program Files\7-Zip`. Controlla che non sia comparsa una seconda copia e che la **Cronologia** indichi l’esito verificato. Annota separatamente un eventuale riavvio richiesto o una verifica ancora in attesa.

## Desktop · ripgrep Portable

Il caso osservato è **BurntSushi.ripgrep.MSVC 15.2.0 → 16.0.0**, senza sostituzione MSI. Serve a verificare che WinGet aggiorni proprio la copia Portable alla quale punta il comando `rg.exe`. Evita di usarla mentre l’aggiornamento è in corso.

```powershell
winget list --id BurntSushi.ripgrep.MSVC --exact --source winget --details
Get-Command rg.exe -All | Select-Object Source
```

Prima dell’installazione individua il comando della copia elencata e annota il suo percorso, l’identificatore locale, l’ambito, l’architettura e la directory del pacchetto. Se sul PATH ci sono più copie di `rg.exe`, usa il **percorso assoluto del comando registrato da WinGet**. Esegui `& 'percorso completo di rg.exe' --version` prima e dopo. Per un alias verifica la destinazione con `Get-Item -LiteralPath 'percorso completo di rg.exe' | Select-Object FullName,Target`. Se WinGet ha aggiunto la directory direttamente al PATH, controlla l’eseguibile in quella directory. Il percorso interno può includere il numero della nuova versione e deve restare nella directory del medesimo pacchetto.

La prova passa se WinGet riporta **16.0.0** nello stesso ambito e per la stessa copia, l’alias registrato restituisce `ripgrep 16.0.0` e la Cronologia indica esito verificato. Una nuova scansione su ciascun PC deve ritirare l’offerta appena soddisfatta. Conserva l’esito effettivo anche quando differisce da quello atteso.
