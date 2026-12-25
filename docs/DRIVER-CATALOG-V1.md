# Catalogo driver firmato e installer EXE

## Stato e uso

**Inventario D17–D18** · [Driver e chipset](DRIVER-INVENTORY-D18.md) riunisce i dispositivi nella tabella. I riferimenti specifici si aprono dai dettagli della riga. I controlli generali di sicurezza e gli strumenti dei produttori sono in Avanzate. Le descrizioni delle interfacce precedenti restano documentazione delle rispettive prove.

**Aggiornamento D15** · La [guida audio e radio](DRIVER-BOARD-D15.md) separa il codec Realtek ALC897, il Wi-Fi RZ616 e la radio Bluetooth USB effettivamente associata. Verifica locale dei driver di base, senza installazioni.

**Aggiornamento D14** · La [guida al chipset AMD](DRIVER-CHIPSET-D14.md) separa il pacchetto registrato dalle versioni Windows 11 di sei componenti e descrive la verifica locale dei singoli cataloghi. Nessuna installazione di chipset o firmware.

**Aggiornamento D13** · La [guida AMD Radeon integrata](DRIVER-RADEON-D13.md) illustra il confronto datato per il Ryzen 7 7800X3D sulla MSI MS-7E16 e la verifica locale dei file già presenti. L’installazione della GPU è esclusa. Il chipset resta separato.

**Aggiornamento D12** · La [guida NVIDIA](DRIVER-NVIDIA-D12.md) descrive il profilo RTX 4070 Ti per il solo confronto informativo Game Ready e la verifica locale di un EXE preciso. Il contatto con NVIDIA avviene solo tramite il pulsante dedicato. Nessuna integrazione nel percorso installabile e nessuna estensione del recupero di rete alla GPU.

**Aggiornamento D11** · La [guida Realtek Ethernet](DRIVER-TRIAL-D11.md) descrive un profilo CAB limitato a un solo ID completo e a un solo driver di partenza. La variante temporanea è separata sia dalla build ordinaria sia da quella Intel. La prova fisica richiede un’autorizzazione distinta.

**Aggiornamento D10** · La [guida Intel Wi-Fi ed Ethernet](DRIVER-TRIAL-D10.md) descrive la variante di prova firmata e temporanea, i blocchi OEM e la verifica separata di presenza nel Driver Store, associazione, collegamento e riavvio. La build ordinaria senza catalogo mantiene la prova disabilitata.

**Aggiornamento D9** · La [guida della prova locale](DRIVER-RECOVERY-D9.md) descrive i nuovi requisiti per backup, recupero e consenso. In questa fase il percorso diretto è circoscritto ai profili Intel Wi-Fi ed Ethernet. Bluetooth e gli altri installer EXE restano esclusi dalla prova. Il catalogo di produzione non è attivo.

D6 e D7 sono predisposti per il canale locale di UpdateCenter. La build ordinaria senza chiave pubblica usa il catalogo incorporato. Se questo è vuoto non produce offerte aggiuntive e non contatta il canale esterno. Le regole di Windows Update restano in vigore.

In una build configurata, la scansione driver locale richiede un solo documento a un indirizzo fisso, senza inviare identificativi hardware, modelli o versioni del PC. Il percorso previsto è `https://raw.githubusercontent.com/Illidan0S/UpdateCenter/driver-catalog/v1/catalog.signed.json`. Non occorrono file di configurazione nella cartella utente. Il canale non viene consultato dall’agente LAN.

Il rilascio del primo catalogo richiede una chiave dedicata ECDSA P-256 custodita dal responsabile del rilascio. Il parametro di build `UpdateCenterDriverCatalogPublicKey` contiene la sola chiave pubblica SPKI in Base64. Il codice non accetta chiavi da rete, documenti o piani forniti dall’utente. Il cambio di chiave richiede una build aggiornata e apre una cache separata. Il rinnovo delle voci con la stessa chiave e profili già supportati può avvenire senza ricompilare.

## Documento da firmare

Esempio puramente illustrativo di ritiro di tutte le offerte. Utilizzare orari UTC correnti e un progressivo nuovo. Conservare il documento e i progressivi pubblicati in un registro di rilascio.

```json
{
  "purpose": "UpdateCenter.DriverCatalog.v1",
  "sequence": 42,
  "issuedUtc": "2026-12-23T09:00:00Z",
  "expiresUtc": "2027-01-06T09:00:00Z",
  "catalog": {
    "schemaVersion": 1,
    "catalogVersion": "1.0.3",
    "entries": []
  }
}
```

Usare UTF-8 senza BOM, proprietà camelCase, nessun duplicato, valore nullo o campo sconosciuto. La sequenza è intera positiva e crescente. Durata massima 30 giorni. L’elenco è completo, con al massimo 1024 voci e identificativi univoci anche ignorando maiuscole e minuscole. La busta JSON finale, fino a 1 MiB, contiene `payload` e `signature` in Base64 standard. La firma usa SHA-256 e il formato IEEE P1363 sui byte esatti del documento.

Lo script `scripts/New-SignedDriverCatalog.ps1` richiede PowerShell 7.6 e un oggetto ECDsa di firma già disponibile al responsabile del rilascio. Accetta `-PayloadPath`, `-OutputPath` e `-SigningKey`. Non esporta la parte privata e non sovrascrive una destinazione esistente. Restituisce la chiave pubblica. Verifica i metadati e la firma. Prima di pubblicare, controllare anche tutte le voci con il verificatore dell’app e con una revisione dei pacchetti. Lo script non pubblica nulla.

## Profili

Ogni voce dichiara `id`, `vendor`, `deviceName`, `version` a quattro parti, `hardwareIds` con un solo ID completo, `architectures` con x64, `minimumWindowsBuild` da 17763 ed eventualmente `maximumWindowsBuild`, `releasePageUrl`, `downloadUrl`, `sha256`, `signerSubjects` con i nomi distintivi completi e `packageType`. Il campo facoltativo `requiresRestart` permette di anticipare l’avviso nel riepilogo. Solo i profili supportati dal codice possono generare offerte.

- `zip-inf` mantiene i vincoli del pacchetto di rete semplice.
- `exe-net-v1` resta limitato alle schede di rete x64. Richiede un eseguibile Windows autonomo approvato, un’origine HTTPS ammessa, un solo firmatario atteso coerente con il marchio e un dispositivo funzionante univoco. GPU, chipset, audio e radio Bluetooth sono esclusi da questo profilo.
- Gli EXE e lo ZIP Ethernet richiedono anche `activeInfSha256`, l’impronta SHA-256 del singolo INF che Windows dovrà usare dopo l’aggiornamento. È diversa dall’impronta del pacchetto. L’identificativo del piano lega questa impronta e tutti i campi della voce firmata alla conferma e alla registrazione in cronologia. Per lo ZIP Wi-Fi l’impronta è già fissata nel profilo e il campo va omesso.
- Prima della firma verificare con il produttore i requisiti OEM e le condizioni applicabili. Ammettere esclusivamente pacchetti il cui comportamento sia stato verificato, senza firmware, BIOS, software aggiuntivo, download secondari, riavvio forzato o aggiornamenti di altre periferiche. Richiedere che il processo attenda il completamento. Autenticità e hash identificano l’EXE ma non dimostrano questi comportamenti. Il profilo non esegue un’analisi universale dei contenuti degli installer proprietari.

## Intel D8

**Verifica offline completata per le tre distribuzioni indicate. Offerte di produzione disattivate.** Le verifiche identificano il contenuto dei pacchetti e le condizioni di applicabilità. L’inventario dei dispositivi è simulato. Il comportamento di installazione, il funzionamento fisico e il riavvio restano da collaudare. Nessuno dei file Intel è incluso nei sorgenti o nelle patch.

Ogni voce richiede una sola istanza fisica coerente, una voce firmata specifica del dispositivo e un driver attivo firmato e funzionante. Usare in `version` la versione del driver sottostante. Lo SHA-256 atteso dal catalogo si aggiunge allo SHA-512 della distribuzione pubblicata da Intel. Il cambio di release richiede una nuova verifica del profilo.

| Profilo | Applicabilità della versione esaminata | Esito offline |
| --- | --- | --- |
| `zip-intel-wifi-24.90.0` | [Intel Wi-Fi 24.90.0](https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html), classe Net, x64 dalla build 17763, versione 24.90.0.3. Usare il nome esatto AX210 oppure AX211 come definito in `IntelWifiRelease` e l’ID completo elencato da `IntelWifiInf.ReviewedTargets`. | ZIP D3 originale, 25 file, due CAT e 29 associazioni verificate da Windows. Confermati 8 ID AX210 e 60 AX211, due sezioni Windows e 237 ID da considerare nel controllo di unicità. I quattro percorsi AX211 sono stati provati con il vero `Netwtw6e.INF`. Un piano con un’istanza dell’altro modello viene respinto. |
| `zip-intel-ethernet-v1` | [Intel Wired 31.3](https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html), classe Net, Windows 11 x64 workstation dalla build 22000, versione 2.1.5.12. `Intel(R) Ethernet Controller I225-V` con DEV_15F3 oppure `Intel(R) Ethernet Controller I226-V` con DEV_125C, VEN_8086 e SUBSYS esatto. I225-V richiede anche revisione 01, 02 o 03 negli ID hardware. Per I226-V l’INF non specifica una revisione. | Solo il gruppo W11 con e2fn.inf, e2fn.sys, e2fnmsg.dll ed e2fn.cat. Sono fissati i quattro hash. Il CAT copre tutti e tre i membri. L’INF usa pci.inf di Windows e la DLL dei messaggi del registro eventi. Verificati 22 ID per il controllo delle altre istanze. Sono esclusi componenti server, altri programmi e strumenti NVM. |
| `exe-intel-bluetooth-v1` | [Intel Wireless Bluetooth 24.90.0](https://www.intel.com/content/www/us/en/download/18649/intel-wireless-bluetooth-drivers-for-windows-10-and-windows-11.html), classe Bluetooth, x64 dalla build 19045 per scelta prudenziale del profilo, nome `Intel(R) Wireless Bluetooth(R)`, versione 24.90.0.3. Solo ID USB VID_8087 con PID_0032 o PID_0033 e con suffisso obbligatorio `&REV_0000` o `&REV_0001`. | Verificati formato PE, firma Authenticode Intel e catene CAT dei due gruppi INF/SYS. Ciascun PID è vincolato a un INF diverso. Il percorso dell’istanza può omettere la revisione, che deve comparire tra gli ID hardware. Un PID generico, una revisione diversa e i soli ID compatibili sono insufficienti. |

### Identità dei file verificati

| File | SHA-256 |
| --- | --- |
| WiFi-24.90.0-Driver64-Win10-Win11.zip | `59E0310F2068530E9DF5CBE0C440478C69E67B974785B12F66D256616C9CB125` |
| Netwtw6e.INF | `E7AA49E4A6FD20AB9ED5A8AA484E824706335D97D7898D317F9886FFBAB5C10E` |
| Wired_driver_31.3_x64.zip | `A37D947825012859EB30A8A2D9F5F9FD5E5FA3B1DBE2DF75272AF8AAE44B8CCB` |
| e2fn.inf | `BD132CABFCA10B651B02588DF2DD6B5D78DC8B6DE3B08E7122D13DBE3A823B0C` |
| BT-24.90.0-64UWD-Win10-Win11.exe | `020F395421B3D4FAE7B281AAEC037BE27BADE737FB0695ABB7CF574FC49967D8` |
| ibtusb.inf del PID_0032 | `B9E7846DF5E916D82777D3CD4441004162EAA3F91A1B29208FF57EB9017CFFF4` |
| ibtusb.inf del PID_0033 | `D4B9CFA92AB3967EC7985F0FFD329CA338F9DFD78CC2416ECFF764342027462A` |

### Limiti e consenso

Le offerte sono locali, facoltative e da selezionare singolarmente. Serve una verifica aggiornata di firma, catalogo, istanza e versione. La presenza di un altro destinatario possibile blocca la proposta. Per l’EXE Bluetooth il veto copre una seconda funzione USB Intel e le cinque famiglie PCI Intel individuate nel pacchetto, anche in assenza di driver associato. Windows Update mantiene la precedenza. Se la classe WUA USB o Bluetooth è incerta, la radio resta in sola verifica. Sono previsti avvisi IT/EN sul rischio di perdere la connessione o l’uso delle periferiche Bluetooth. Predisporre un metodo di controllo alternativo.

**Bluetooth richiede una decisione prima dell’attivazione.** I due INF richiesti includono un riferimento alla sezione Windows `BthMsftHciExtensionsTelemetryOptIn.HW` di bth.inf e alla diagnostica WPP. Questi riferimenti sono esposti nel consenso. L’analisi statica non dimostra l’invio di dati e non chiarisce l’effetto delle impostazioni locali. Non approvare l’EXE per la produzione finché non è stata verificata la compatibilità con il vincolo di assenza di telemetria, inclusi il comportamento dei componenti aggiuntivi e le condizioni OEM. Nessuna impostazione di Windows è stata modificata nei test.

Per tutti i modelli mancano le prove su hardware autorizzato. La chiave temporanea e le voci di collaudo con inventario simulato non devono mai essere distribuite. La build ordinaria non dispone della chiave di produzione e il catalogo incorporato rimane vuoto.

## Flusso e limiti

Il documento verificato sostituisce per intero il precedente. La cache per chiave usa il blocco, il recupero e la scrittura atomica M2. La stessa sequenza è accettabile solo per il medesimo contenuto. Una cache scaduta non autorizza aggiornamenti e conserva la soglia per il confronto con la prossima revisione. La soglia locale dipende dalla presenza di una copia autentica recuperabile. La cache è scrivibile dall’utente. Per questo il processo elevato richiede anche una conferma online della stessa revisione e ricontrolla la copia firmata dopo l’inventario. Se la scansione non può aggiornare il documento, le eventuali offerte ancora valide sono di sola consultazione.

L’installer richiede selezione individuale, consenso e UAC. Il download dell’EXE rifiuta i reindirizzamenti, utilizza una directory privata e un nome fisso e controlla formato PE, SHA-256, firma Authenticode nativa e identità del firmatario sul file bloccato. La verifica di attendibilità usa la cache locale delle revoche. Il lancio usa la directory privata senza shell o argomenti forniti dal catalogo. Pausa e annullamento sono controllati prima dell’avvio. Il processo già avviato viene atteso senza interruzione forzata.

Un codice zero richiede ancora verifica sull’istanza, sulla versione, sullo stato PnP e sull’impronta dell’INF attivo. I codici 3010 e 1641 rinviano la conferma. La successiva apertura o scansione riusa l’inventario locale disponibile. Per un riavvio richiesto servono sia l’evento di avvio del kernel sia un tempo di attività coerente. Senza prova la verifica resta sospesa. I piani storici servono solo a verificare l’esito e non rilanciano mai gli installer. La riconciliazione post-riavvio copre gli EXE e i profili Intel Wi-Fi ed Ethernet che dispongono dell’impronta prevista. Per Bluetooth è richiesta la stessa radio di classe Bluetooth.

## Prove isolate

Le modalità console dedicate sono `--driver-signature`, `--driver-feed`, `--driver-feed-recovery`, `--driver-stage`, `--driver-exe` e `--deferred-driver`. Per il controllo con chiave di test, `scripts/Test-DriverCatalogSigning.ps1 -Directory <nuova-cartella>` produce una chiave pubblica e due buste fittizie. La chiave privata è temporanea. Compilare solo la copia di collaudo con la chiave pubblica effimera e passare il percorso assoluto locale di `fixture.json` alla modalità `--driver-provisioned`. Questa prova usa un trasporto simulato e non esegue il piano. Non distribuire la build di prova né il catalogo fittizio.

Per D8 usare `--intel-wifi-synthetic`, `--intel-ethernet-inf` e `--intel-connectivity` nella build ordinaria. La modalità `--intel-provisioned` accetta il percorso assoluto di `intel.json` prodotto dallo stesso script e richiede la build di prova con chiave effimera. Verifica piano salvato, riepilogo di consenso IT/EN, privilegi, riconferma e rifiuto di un URL alterato. Rimuovere la chiave ricompilando la build ordinaria e controllare che rifiuti la busta di prova.

### Prove sui pacchetti originali

Usare una copia di collaudo, la build ordinaria senza chiave di test, un TEMP isolato e i file Intel ottenuti legittimamente. Usare percorsi locali assoluti. I test HTTP sono simulati. WinVerifyTrust usa la cache locale per la revoca e non richiede accesso alla rete. L’esito è riferito allo stato della cache nel momento del controllo.

- `--intel-wifi <zip>` verifica lo ZIP Wi-Fi D3 e i percorsi AX210 e AX211.
- `--intel-wired-real <zip>` verifica il sottoinsieme W11 Ethernet, la firma di ciascun membro e l’assenza di offerte ambigue.
- Per Bluetooth, `scripts/Expand-IntelBluetoothFixture.ps1 -Package <exe>` controlla entrambi gli hash e usa 7-Zip già presente sul PC di sviluppo per estrarre sei membri con nomi opachi. Passare la cartella restituita a `--intel-bluetooth-real <exe> <cartella>`. L’estrazione è statica. L’EXE, l’MSI incorporato e i driver non vengono eseguiti. 7-Zip non è una dipendenza di UpdateCenter.

La verifica offline non sostituisce le prove di installazione, il controllo dei requisiti OEM e il collaudo del recupero su una macchina di prova.
