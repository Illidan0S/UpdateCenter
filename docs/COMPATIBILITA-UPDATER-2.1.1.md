# Aggiornamento diretto alla 2.1.1

## Percorsi verificati offline

| Sorgente ufficiale | Setup | Portable | File storici richiesti |
| --- | --- | --- | --- |
| 2.1.0 corretta | Diretto | Diretto | 5 |
| 2.0.2 | Diretto | Diretto | 5 |
| 2.0.0 corretta | Diretto | Diretto | 4 |

Le sei combinazioni hanno superato le prove offline sui pacchetti candidati della 2.1.1. Il workflow ripete le prove sui file della distribuzione prima della pubblicazione. Le [note in italiano e inglese](RELEASE-2.1.1.md) spiegano come aggiornare.

La sola versione visualizzata non identifica le due edizioni della 2.0.0 e della 2.1.0. Contano i byte delle distribuzioni corrette. Le prime edizioni sostituite, la 2.0.1 ritirata e le versioni 1.x richiedono il passaggio manuale. Vale anche per Portable su condivisioni di rete o percorsi con reparse point non ammessi.

## Controlli

- Il client di partenza sceglie il formato già in uso dalla release stabile più recente. Nessun aggiornamento intermedio. Conservare i controlli su origine, versione, dimensioni, checksum e manifesto della destinazione. La sorgente 2.0.0 corretta precede l’introduzione del manifesto.
- Setup conserva AppId, account, directory e consenso UAC. Per l’aggiornamento interno con /SELFUPDATE controlla la coppia versione e SHA-256 di UpdateCenter.exe installato. L’hash corrisponde al Portable della stessa distribuzione. L’installer ha un digest distinto. Un eventuale recupero dopo la copia richiede il precedente Setup ufficiale verificato.
- Portable conserva l’originale fino alla conferma di avvio. Il processo di origine gestisce la sostituzione. Se manca la conferma e il nuovo processo è terminato, può ripristinare l’originale. Se il processo resta attivo, conserva la copia di recupero.
- Le verifiche dei profili usano i tre client storici per scrivere dati fittizi. La nuova build controlla le preferenze, la cronologia con una verifica pendente, l’identità del controller e gli abbinamenti prima e dopo il salvataggio. Il servizio Agent resta spento.

## Prove distinte

Dopo la build Release, eseguire dalla radice con PowerShell 7. Le variabili $p200, $p202 e $p210 indicano cartelle separate con i file ufficiali completi. Le prove locali usano directory temporanee isolate e non avviano gli installer.

```powershell
$origini = @{
    Public200Directory = $p200
    Public202Directory = $p202
    Public210Directory = $p210
}
.\Tests\Migration211.Tests.ps1 @origini
```

Questo controllo preliminare usa un’offerta simulata, file di testo inerti e un manifesto di prova generato dallo stesso script di rilascio. Verifica anche i parametri del comando Setup senza avviarlo. Il risultato atteso è `PASS Migration211OfflinePreflight`. Non produce una ricevuta di migrazione sui pacchetti.

Per ripetere il collaudo usare la build di rilascio corrispondente e la cartella $candidato con il Portable, il Setup, i due file .sha256 e UpdateCenter-v2.1.1-update.json. La distribuzione senza firma richiede l’approvazione esatta del tag v2.1.1 secondo la procedura del progetto. La sola modifica del numero di versione non la concede.

```powershell
.\Tests\Verify-ReleaseMigration.ps1 -CandidateDirectory $candidato @origini
```

Richiedere `PASS FinalMigration211` con i cinque SHA-256. Il workflow confronta tutti e cinque i digest prima di pubblicare. Una diversa build richiede un nuovo collaudo. Il test locale non dimostra l’offerta su GitHub, l’elevazione UAC o il primo avvio interattivo.
