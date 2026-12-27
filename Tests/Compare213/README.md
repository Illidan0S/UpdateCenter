# Confronto tra 2.1.2 e 2.1.3

Questo progetto usa gli assembly Release già compilati. È esterno alla soluzione e non viene distribuito insieme all’app. Usa il nome dell’assembly di test per accedere ai componenti interni e un profilo temporaneo GUID per ogni esecuzione. Il dispatcher WPF è quello del processo di prova.

## Preparazione

Compila la soluzione con l’SDK di global.json in due directory separate, una per il tag v2.1.2 (commit 2fe2b0d) e una per il codice della 2.1.3. Mantieni intatta la copia di confronto. Copia Compare213.csproj e Program.cs da questa directory nella sottocartella `_output/Compare213` della 2.1.2, così il percorso relativo degli assembly resta uguale.

Nella directory di ciascun progetto Compare213 esegui il comando corrispondente.

```powershell
# Solo per la copia pubblica v2.1.2
dotnet build Compare213.csproj -c Release -p:CompareBaseline=true

# Solo per la candidata 2.1.3
dotnet build Compare213.csproj -c Release
```

Dopo ogni modifica al programma ricompila prima la soluzione e poi questo progetto. Dalla radice della candidata usa il percorso che corrisponde alla versione desiderata.

```powershell
$probe = '.\Tests\Compare213\bin\Release\net10.0-windows10.0.17763.0\win-x64\UpdateCenter.SmokeTests.exe'
& $probe mock
& $probe ui
```

Per la 2.1.2 sostituisci il percorso iniziale `.\Tests` con il percorso assoluto di `_output` nella copia v2.1.2.

## Prove

- `mock` esegue un riscaldamento e 21 scansioni cronometrate. Simula le risposte delle fonti. Usa la stessa logica di aggregazione, selezione, persistenza e completamento dell’app. La misura include l’attesa delle fonti e la pubblicazione nel modello dell’interfaccia. Il rendering della finestra è escluso.
- `ui` salva la Home e l’elenco aggiornamenti in `_output/compare-213` della directory di lavoro. Le finestre sono fuori schermo, con i comandi applicativi disattivati e dati di esempio uguali nelle due versioni. Per la versione pubblica 2.1.2 usa un account Windows di prova per isolare anche la lettura dell’elenco Controller. Il codice originale risolve quel percorso indipendentemente da AppPaths.
- `readonly` esegue una scansione locale dei dispositivi e consulta le fonti reali, compreso Windows Update. Richiede un PC Windows con accesso ai servizi. Usa solo comandi di rilevamento WinGet e rimuove l’accettazione automatica degli accordi. Non seleziona comandi di installazione, non installa aggiornamenti e non cambia i servizi. Esegui le prove una alla volta alternando l’ordine fra le coppie. Confronta gli esiti e la disponibilità delle fonti prima di confrontare i tempi.
- `os` è disponibile solo nella candidata. Consulta separatamente Windows Update per gli aggiornamenti ordinari del sistema. Non entra nel tempo della scansione programmi, driver e runtime.

## Interpretazione

Ogni scansione misurata scrive una riga JSON. `FirstMs` indica la prima aggiunta alla raccolta di offerte e vale −1 se non compare alcuna riga. `TotalMs` arriva al ritorno di ScanAsync. La stima facoltativa delle dimensioni rinviata alla revisione non rientra in questo intervallo. `OfferDigest` confronta l’insieme ordinato di tipo, ID, versioni, idoneità e selezione. Non confronta l’ordine a video, le revisioni WUA o i testi degli avvisi. Questi aspetti richiedono le prove mirate.

Le cache del sistema, l’accesso alla rete e il carico della macchina variano. Riporta separatamente la mediana delle prove reali e quella delle prove simulate. Per le 21 osservazioni simulate, il percentile 95 con il metodo del rango più vicino corrisponde al ventesimo valore in ordine crescente.
