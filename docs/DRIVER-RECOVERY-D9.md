# D9 · Prova locale dei driver di rete Intel

## Disponibilità

La prova riguarda le offerte dirette Wi-Fi ed Ethernet riconosciute dai profili Intel D8. La build ordinaria resta priva della chiave di produzione e il catalogo incorporato è vuoto. Il pulsante di prova non sblocca pacchetti, non attiva Bluetooth o EXE e non esegue scansioni. Windows Update conserva il proprio percorso. L'agente LAN non abilita la prova.

## Percorso nella copia di sviluppo

1. In **Driver e chipset** scegliere **Attiva per la sessione**. La conferma iniziale vale solo fino alla chiusura dell'app. Disattivando la prova si revocano le selezioni interessate.
2. Avviare una nuova scansione. Solo una corrispondenza univoca, autorizzata dal catalogo firmato, senza conflitti con Windows Update, può essere selezionata. Le offerte precedenti non diventano installabili retroattivamente.
3. Scegliere manualmente un solo driver, togliendo la selezione agli altri aggiornamenti. Il riepilogo finale espone il rischio di disconnessione e i limiti del recupero. Il runner elevato accetta il piano esatto una volta sola tramite il canale di consenso locale. Un file di piano o un argomento di avvio non basta.
4. Per questa prova servono alimentazione di rete verificabile, almeno 1 GiB libero sull'unità di sistema e un'altra scheda Wi-Fi o Ethernet fisica, attiva con indirizzo e gateway. Sono soglie prudenziali dell'app. Il collegamento alternativo deve essere distinguibile da quello aggiornato. Una VPN, un duplicato o una scheda con identità incerta non bastano. Il controllo è passivo e non dimostra l'accesso a Internet.
5. Il pacchetto in arrivo deve superare i controlli D8. Prima dell'installazione viene esportato il solo pacchetto OEM attivo, con controllo dell'INF, della versione, della firma Windows del catalogo e dei suoi membri. Dopo il backup vengono ricontrollati catalogo, istanza, driver attivo, alimentazione, spazio, rete e stato della coda. Il controllo di pausa o annullamento precede anche l'avvio nativo. A operazione iniziata non viene terminato l'installer.

## Backup e recupero

La cartella fissa è `%ProgramData%\UpdateCenter-DriverBackups`. Ogni acquisizione ha una cartella GUID propria. Proprietà e accessi sono limitati agli amministratori e a SYSTEM. I nomi dei file vengono dall'enumerazione della cartella protetta. Percorsi reindirizzati, collegamenti fisici multipli e flussi aggiuntivi sono rifiutati. Il manifest viene pubblicato solo alla fine. In caso di errore si tenta di rimuovere soltanto l'esportazione appena creata. Un residuo incompleto o bloccato può rimanere privato e non viene usato per il recupero. Le copie valide restano disponibili anche se un controllo successivo impedisce l'installazione. Non c'è cancellazione automatica delle copie valide.

La forma accettata è un pacchetto Net con un INF pubblicato come `oemN.inf`, un CAT, almeno un SYS e un insieme piatto di membri SYS, DLL o DAT dichiarati dall'INF. È ammessa una singola sottocartella di esportazione. Limiti di 128 file, 128 MiB per file e 512 MiB complessivi. Un pacchetto OEM diverso, incompleto o non verificabile blocca la prova. Non si presume copertura di ogni personalizzazione OEM.

**Driver e chipset → Recupera driver** resta disponibile con prova disattivata e senza una connessione alternativa. Richiede elevazione. Selezionare una copia e scegliere **Verifica backup**. Il processo elevato legge l'archivio locale protetto e ricontrolla i file prima di proporre il ripristino. Non accetta percorsi o identificativi di backup dalla riga di comando e non scarica pacchetti. Se il driver originale è già attivo, sano e corrispondente all'impronta, lo comunica senza reinstallarlo.

Per un cambiamento servono una sola istanza corrispondente, un driver associato firmato con versione e impronta INF della destinazione D8 e una conferma esplicita, con risposta iniziale negativa. Una scheda guasta può essere riconosciuta. Una scheda assente, scollegata, senza driver associato o una versione intervenuta successivamente non autorizzano il ripristino. In questi casi consultare Gestione dispositivi o il supporto del costruttore.

Il recupero prepara il pacchetto e cerca un solo candidato compatibile nell'INF pubblicato per quell'istanza. Prima dell'associazione ricontrolla il driver attivo. Un rifiuto dopo la preparazione può lasciare il pacchetto nel Driver Store. Nessuna disinstallazione preventiva, cancellazione dal Driver Store, sequenza di tentativi o riavvio automatico. L'esito è verificato solo se Windows conferma istanza, firma, versione, stato PnP sano e impronta del driver salvato. Un riavvio richiesto e un riscontro inconcludente sono segnalati separatamente. Dopo un riavvio è possibile riaprire **Verifica backup** per controllare lo stato.

## Verifiche e limiti

Le modalità console isolate sono `--driver-experimental`, `--driver-network-guard`, `--driver-backup`, `--driver-restore` e `--driver-safety-layout`. Usano una radice temporanea GUID. Il file system e le ACL della prova sono reali con proprietario di test. L'esportatore, il riscontro CAT del backup, le schede, l'inventario e gli effetti nativi sono simulati. I render WPF vengono prodotti in memoria sui controlli reali con dati di esempio. Nessun test D9 dimostra la riuscita di un aggiornamento o del recupero su hardware fisico.

Riferimenti tecnici Microsoft per [esportazione PnPUtil](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax), [proprietà delle schede](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/legacy/hh968170%28v%3Dvs.85%29), [preparazione dell'INF](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupcopyoeminfw) e [associazione al dispositivo](https://learn.microsoft.com/en-us/windows/win32/api/newdev/nf-newdev-diinstalldevice).
