# Driver e chipset nella 2.1.2

In **Driver e chipset** premi **Scansiona** per aggiornare i risultati. Il comando usa la scansione di Update Center. I dati locali disponibili all’avvio possono precedere la ricerca online. Cerca un nome, una versione, un fornitore, un ID o un file INF. Combina categoria e stato. Il numero in basso confronta le righe filtrate con l’inventario completo.

## Che cosa misura la tabella

L’inventario unisce i dispositivi Plug and Play rilevati e i driver associati esposti da Windows. Ogni [ID di istanza](https://learn.microsoft.com/en-us/windows-hardware/drivers/install/device-instance-ids) distinto ha una riga, anche per due periferiche identiche. Le osservazioni ripetute della stessa istanza vengono riunite. L’assenza di un nome noto, di un driver o di una guida del produttore non esclude un dispositivo. I record privi di ID restano esclusi dal conteggio e possono impedire un’associazione ambigua. L’inventario non pretende di elencare tutti i pacchetti inattivi conservati nello store o tutti i servizi del kernel.

| Stato | Interpretazione |
| --- | --- |
| Aggiornamento disponibile | Esiste un’offerta associabile a questa istanza oppure un confronto INF esatto con una versione superiore. Il pulsante di navigazione verso Aggiornamenti compare solo per un’offerta utilizzabile presente nella lista. |
| Da verificare | Identità ambigua, fonte discordante o riferimento che richiede verifica del modello, del ramo o del pacchetto. |
| Nessuna offerta da Windows Update | La ricerca è terminata senza un’offerta associata alla riga. Altre fonti potrebbero avere versioni diverse. |
| Allineato alla fonte | La versione coincide con il riferimento esatto e datato della fonte indicata. |
| Verifica non completata | Mancano risultati attendibili per una ricerca fallita o parziale. Se esiste già un’offerta esatta, i limiti delle altre fonti rimangono nei dettagli. |
| Non verificato | È disponibile solo l’inventario locale. |

Un trattino indica un dato assente. Per Windows Update si preservano l’identità e la revisione dell’offerta. [DriverHardwareID](https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nf-wuapi-iwindowsdriverupdate-get_driverhardwareid) può indicare una compatibilità generica. [DriverVerDate](https://learn.microsoft.com/en-us/windows/win32/api/wuapi/nf-wuapi-iwindowsdriverupdate-get_driververdate) è una data. La versione numerica disponibile resta vuota quando richiederebbe di dedurla dal titolo o dalla data.

I tre contatori si riferiscono all’intero inventario. **Problemi PnP** è una diagnosi indipendente. Per esempio, una periferica può al contempo avere un problema e ricevere un’offerta. Il conteggio delle righe con offerte esatte può differire dal numero di pacchetti che Windows propone al PC.

## Dettagli e limiti

Apri **Dettagli** o premi Invio sulla riga. Controlla la fonte, la data della verifica, il tipo di corrispondenza, il driver installato, gli identificativi e gli eventuali problemi. Esc chiude il pannello. In una finestra stretta trovi qui anche le informazioni che non entrano nella tabella.

Le guide servono a consultare il supporto ufficiale. Una guida, un riferimento locale o una data più recente non abilitano l’installazione. I profili verificati restano limitati ai componenti e alle varianti descritti nelle [note del catalogo](DRIVER-CATALOG-V1.md). **Avanzate** raccoglie gli strumenti generali. Nessun aggiornamento diretto sperimentale dei produttori è abilitato nel candidato ordinario.

## Prove riproducibili

Nella copia isolata compilata in Release, esegui separatamente UpdateCenter.SmokeTests.exe con gli argomenti seguenti. Usa una cartella temporanea dedicata. I test impiegano dati sintetici e non installano driver.

- --inventory-baseline verifica le quattro regressioni iniziali.
- --inventory-engine verifica identità, offerte, versioni, fonti e conteggi su un PC fittizio.
- --wua-coverage usa sorgenti simulate e controlla la gestione degli errori.
- --inventory-ui usa i pulsanti WPF reali con servizi sostituiti, salva le anteprime e controlla la navigazione su 500 dispositivi. La console indica il percorso temporaneo.

Queste prove non misurano la copertura dei cataloghi online sul singolo PC. Non certificano funzionamento, installazione o ripristino fisici.
