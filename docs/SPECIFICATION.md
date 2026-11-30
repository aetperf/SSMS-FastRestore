# SSMS FastRestore : spécification fonctionnelle et technique

| | |
|---|---|
| Statut | **v0.2** : décisions du 2026-11-21 intégrées ([§ 15](#15-décisions)) |
| Date | 2026-11-21 |
| Dépôt | `aetperf/SSMS-FastRestore` (org qui porte les informations de signature d'ARPE), licence **Apache-2.0** |
| SSMS ciblés | **22**, **21** et **20** (SSMS 20, 32 bits : une build dédiée, voir §2.3) |
| Composants commerciaux requis (non inclus) | FastTransfer ≥ 1.1.0, qui embarque les drivers ADBC ArpeMSBackup et ArpeMSSQL ; licence FastTransfer contenant le bloc ARPE ADBC DRIVER |

---

## 1. Objectif

Restaurer **une ou plusieurs tables** d'une base SQL Server à partir de ses sauvegardes (full + différentielle),
**sans restaurer la base entière**, directement depuis l'Object Explorer de SSMS.

La lecture des `.bak` se fait **sans instance SQL Server intermédiaire** grâce à FastTransfer 1.1
(`--sourceconnectiontype backup_mssql`, driver ArpeMSBackup) ; les lignes sont chargées dans une nouvelle table
`<table>_restore_<yyyyMMdd>` de la base cible (même base, autre base ou autre instance).

### 1.1 Cas d'usage

| # | Point d'entrée | Scénario |
|---|---|---|
| UC1 | Clic droit sur une **table** → *FastRestore Table from Backups…* | Des lignes ont été modifiées / supprimées par erreur : on récupère l'état de la table au jour J-n dans `dbo.Orders_restore_20261120`, pour comparer ou réinjecter. |
| UC2 | Clic droit sur une **base** → *FastRestore Tables from Backups…* | Une ou plusieurs tables ont été **droppées**, ou on veut plusieurs tables d'un coup : choix du jour, puis des tables parmi celles trouvées **dans le backup**, avec leurs statistiques ; structure recréée depuis le backup. |
| UC3 | Les deux | **Générer le script** (DDL + commandes FastTransfer) au lieu d'exécuter. |

### 1.2 Contexte d'utilisation retenu

Le DBA utilise **SSMS sur le serveur SQL lui-même**. FastTransfer s'exécute sur la machine où tourne SSMS et
lit les fichiers aux chemins enregistrés dans `msdb`. Aucune correspondance de chemins n'est gérée.

Quand l'instance du nœud Object Explorer n'est **pas** la machine locale
(`SERVERPROPERTY('ComputerNamePhysicalNetBIOS')` ≠ `Environment.MachineName`), l'assistant affiche un
**avertissement permanent** en tête :

> ⚠ FastRestore lit les fichiers de sauvegarde **depuis cette machine** (`<poste>`), aux chemins enregistrés sur
> le serveur `<serveur>`. Les sauvegardes stockées sur les disques locaux du serveur ne seront pas trouvées et
> les jours correspondants n'apparaîtront pas comme restaurables. Pour un usage normal, lancez SSMS sur le
> serveur SQL.

Les chemins UNC enregistrés dans `msdb` restent utilisables depuis un poste distant.

### 1.3 Hors périmètre (v1)

- Restauration à un **instant quelconque** (`STOPAT`) : la granularité est la fin d'un full, d'un diff ou, avec *Apply log backups* (§ 4.6), d'une sauvegarde de **journal**. Un instant à l'intérieur d'un journal n'est pas proposé (le driver 0.8.1 n'a pas encore de `restore_point=asof:` pour les journaux). Les *changements* d'une table que le driver lit dans les journaux (`read_mode`) ne sont pas utilisés.
- Sauvegardes vers **URL**, **bande**, ou **VDI** des outils tiers (Commvault, Veeam, NetBackup, Rubrik…) : affichées comme non lisibles.
- Historique des autres réplicas d'un groupe de disponibilité : seul le `msdb` du serveur local est lu.
- Authentification Entra ID.
- Restauration *en place* (écraser la table d'origine) : interdite par conception.
- Réinjection automatique (MERGE) des lignes restaurées.
- Objets dépendants : index non cluster, contraintes FK / CHECK / DEFAULT, triggers, permissions, statistiques, RLS, masquage.

---

## 2. Faits établis sur les briques

Vérifiés dans les dépôts locaux `FastTransfer` (PR #128, v1.1.0) et `ArpeMSBAK` (driver 0.3.1) le 2026-11-21.

### 2.1 FastTransfer 1.1.0

| Fait | Conséquence |
|---|---|
| Source `backup_mssql` : `--sourceserver` = **répertoire** des backups, `--sourcedatabase` = **noms de fichiers ou motifs séparés par `;`** (full, diff, toutes les bandes), transmis au driver en `adbc.arpemsbackup.path` / `.file`. | Full et diff doivent aujourd'hui être **dans le même répertoire** → dépendance **D6** pour les structures `FULL\` / `DIFF\` (Ola Hallengren). |
| Une source backup **n'accepte qu'une cible `adbc_*`**. | Cible : `--targetconnectiontype adbc_mssql`. |
| Lit **la version la plus récente** que contiennent les fichiers fournis. | L'extension passe **exactement** le full et le diff du point choisi, jamais un motif. |
| Le backup est ouvert et la table cherchée **avant** `--loadmode Truncate`. | Un backup refusé ou une table absente laisse la cible intacte. |
| Méthodes parallèles : `None` et `Physical` (→ `Pages`). | `Physical` au-delà d'un seuil de lignes. |
| `--query` limitée à `SELECT * \| col, … FROM [schema.]table` (+ `TOP n`). | Permet d'exclure des colonnes non supportées (`json`, `vector(n, float16)`). |
| Backups chiffrés / TDE : `--sourceuser` = fichier de clé privée, `--sourcepassword` = mot de passe. | Étape *Certificat* optionnelle. |
| `FASTTRANSFER_BACKUP_RESTORE_POINT` n'accepte que `latest` / `full`. | Choisir un backup set précis → **D4**. |
| La table cible doit exister ; `--mapmethod Name` disponible. | L'extension crée la table ; mapping par nom. |
| Secrets uniquement en argument de ligne de commande. | **D5**. |
| Aucune progression exploitable par programme (pas de compteur pour la cible ADBC). | Barre de progression → **D3** (driver) + **D7** (FastTransfer). |
| Pas de commande de vérification de licence ; `--license` cherche par défaut `FastTransfer.lic` **dans le répertoire courant**, puis à côté du binaire ; exit code 99 sans bloc ADBC. | L'extension passe toujours `--license` explicitement et fixe le répertoire de travail ; vérification préalable → **D8**. |

### 2.2 Driver ADBC ArpeMSBackup 0.3.1

| Fait | Conséquence |
|---|---|
| `ExecuteSchema`, `GetTableSchema`, `GetInfo` supportés ; chaque champ porte son type SQL Server (`ARPEMSBACKUP:type`) et sa nullabilité réelle. | Les **colonnes** d'une table peuvent déjà être reconstruites. |
| **`GetObjects` / `GetTableTypes` non implémentés.** | Pas de liste des tables d'un backup → **D1**. |
| Le catalogue interne décode `sysschobjs`, `sysclsobjs`, `syscolpars`, `sysrowsets`, `sysallocunits` (lignes, partitions, pages), **pas** `sysidxstats` / `sysiscols` ni la compression. | Statistiques (lignes, réservé, données, index) atteignables → **D1** ; index et compression → **D2**. |
| `restore_point` = `latest` \| `full`. | Fichier `WITH NOINIT` à plusieurs diff : seul le plus récent est lisible → **D4**. |
| `restore_point.effective` (JSON : fichiers, sets, GUID, dates) et métadonnées `ARPEMSBACKUP:backup_finish_date` / `backup_chain`. | Contrôle *a posteriori* du point lu. |
| L'ouverture d'un gros backup compressé l'**indexe** (minutes), puis le cache. | Phase longue à rendre visible → **D3**. |
| Win x64 / Linux x64. | Compatible SSMS 21/22 (64 bits). |

### 2.3 SSMS

- **SSMS 21** : shell Visual Studio 2022, 64 bits. **SSMS 22** : shell Visual Studio 2026, 64 bits.
- **SSMS 20** : shell isolé Visual Studio 2017 (15.9), **32 bits**. Ce n'est pas une limite pour FastRestore : le moteur (`FastRestore.Engine.exe`) et FastTransfer tournent dans leurs propres processus x64 ; seules les assemblies chargées dans SSMS (Core, UI, Vsix) le sont, et elles sont AnyCPU. Mais un shell ne charge que des assemblies compilées contre son SDK ou un plus ancien (Shell.15.0 en 15.0.0.0 dans SSMS 20, 17.0.0.0 dans SSMS 21/22) : l'UI et la VSIX sont compilées une seconde fois avec `-p:SsmsTarget=20` (SDK 15.9.3, `bin\ssms20`, `obj\ssms20`). SSMS 20 n'a pas de VSIXInstaller pour les extensions : la build produit le dossier `artifacts\ssms20\FastRestore` (DLL, `FastRestore.Vsix.pkgdef`, `Engine\`, manifeste au format des extensions de SSMS 20, shell isolé `ssms`), copié dans `Common7\IDE\Extensions\FastRestore` par `scripts/install-ssms20.ps1` (droits administrateur, UAC) ; le shell trouve la pkgdef au démarrage (`PkgDefSearchPath`), le fichier `extensions.configurationchanged` lui fait reconstruire sa configuration. Contrat SSMS (`SsmsContractTests`) et clés de thème vérifiés sur SSMS 20.2.
- Microsoft **ne supporte pas officiellement** les extensions tierces (sans les bloquer) et n'a pas de marketplace SSMS ; une galerie communautaire existe ([SSMS Extension Gallery](https://erikej.github.io/SsmsExtensions/)).
- Le menu contextuel de l'Object Explorer passe par des **API non documentées** (`Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer`, `INodeInformation`, `IObjectExplorerService`) → **risque n°1, prototypé en premier** (jalon 0, § 14).

---

## 3. Parcours utilisateur

### 3.1 UC1 — depuis une table

1. Clic droit sur `dbo.Orders` → **FastRestore Table from Backups…** (entrée directe du menu contextuel, avec le logo A&P peint dans la couleur du texte du menu ; pas de sous-menu).
2. **Point de restauration** : calendrier + frise de la journée (§ 4).
3. **Cible** : instance et base (par défaut celles du nœud), schéma (par défaut celui de la table), suffixe (`_restore_{yyyyMMdd}`), nom résultant affiché en direct (✔ disponible / ✖ existe déjà).
4. **Options avancées** (repliées, § 6).
5. **Résumé** : fichiers lus, DDL (onglet), commande FastTransfer (secrets masqués), lignes et taille de la table au point choisi. **Exécuter** / **Générer le script** / **Copier**.
6. **Exécution** : progression, journal, annulation (§ 8).

### 3.2 UC2 — depuis une base

Livré (J3, 2026-11-22), sur le modèle de la maquette fournie, en thème clair et sombre, sans aperçu des données.

1. Clic droit sur la base → **FastRestore Tables from Backups…**
2. **Point de restauration** : calendrier et frise (composant commun aux deux assistants).
3. **Tables** :
   - **Carte d'en-tête** (msdb) : base, badge du type de backup, serveur, version de SQL Server, type, taille (celle du full, plus celle du diff pour un différentiel : `51,4 GB (full) + 2,89 GB (diff)`), début, fin (durée), compression, copy-only. Un bouton ☰ déplie un panneau, **replié à chaque ouverture** : **Backup files** (les fichiers lus, le full puis le diff, avec « part i of n » pour un backup en plusieurs fichiers, leur dossier et leur taille sur disque) et **Database files in the backup** (`msdb.dbo.backupfile` : nom logique, filegroup, chemin, taille, part dans le backup).
   - **Barre** : recherche, badge « N of M picked », total des lignes et des données cochées, *Select visible*, *Select none*, bouton bleu **Restore to Database…**
   - **Grille** des tables du backup (`arpemsbackup.table_stats`, driver 0.4.0) : case à cocher (en-tête : un clic coche toutes les tables visibles, un autre les décoche), schéma, table (⚠ et raison si non restaurable : colonne `json` / `vector(n, float16)`, type non supporté), lignes, réservé, données, index, inutilisé, création, modification ; tri sur chaque colonne.
   - **Détail** de la table sélectionnée : colonnes, type, nullabilité, identity, définition des colonnes calculées (lue dans le backup).
4. **Nommage**, en tableau : suffixe commun (`_restore_{yyyyMMdd}`), **tables en parallèle** (défaut 4, de 1 à 16), une ligne par table cochée avec le nom cible et son état : *libre*, *existe (créée par FastRestore)*, *existe (pas par FastRestore)*. Case **Overwrite** par ligne et en en-tête (tout cocher / tout décocher). **Seule une table créée par FastRestore** (propriété étendue `FastRestore.Source`) peut être écrasée : elle est supprimée puis recréée. Une table utilisateur de même nom bloque : changer le suffixe.
5. **Exécution** : une **barre de progression par table** (indéterminée pendant le transfert, verte terminée, rouge en échec), une barre globale, **Log** qui ouvre et ferme le journal de la table (ouvert d'office en cas d'échec), *Cancel all*. Les tables passent N par N (`SemaphoreSlim`). **Degré de parallélisme par table** (colonne *Degree* de la grille de nommage, modifiable) : par défaut selon la taille des données de la table dans le backup, `1` (un seul flux, `--method None`, sans `--degree`) sous 500 Mo, `-4` (le quart des cœurs, `--method Physical`) jusqu'à 10 Go, `-3` (le tiers) au-delà ; `-4` sans statistiques. Valeurs admises : `1`, `-1` à `-64` (cœurs / N), `2` à `256` (N flux) ; une autre bloque la ligne.

**Cible** (les deux assistants, 2026-11-22) : par défaut l'instance et la base de la source, et le schéma de chaque table source. Sélecteur commun : instance (une autre se rejoint en authentification Windows, *Connect* liste ses bases), base (bases en ligne, accessibles, en écriture, hors bases système) ; **schéma par défaut** (« keep the source schema » ou un schéma de la base cible pour toutes les tables) et **schéma par table** dans la grille (liste des schémas de la base cible). Un schéma absent de la base cible bloque la ligne. Le suffixe peut être vide quand la cible est une autre base **ou un autre schéma** : seule la table source elle-même (même base, même schéma, même nom) est refusée, ligne par ligne (« Source table itself »), même si elle a été droppée depuis le backup. **Écrasement** : avant de lancer, une fenêtre liste les tables qui seront supprimées puis recréées, avec un bouton rouge *Overwrite N tables* ; *Cancel* est le bouton par défaut (Entrée, Échap). Le DDL et les contrôles de noms s'exécutent sur la cible ; FastTransfer reçoit `--targetserver` / `--targetdatabase` / `--targetschema` de la cible.

**Stockage** (les deux assistants) : **filegroup** (« default filegroup », ou un filegroup de données en écriture de la base cible) et **compression** (None, ROW, PAGE, Columnstore), par défaut pour toutes les tables et table par table. La table est créée `ON [fg]` (et `TEXTIMAGE_ON [fg]` si elle a des colonnes LOB), `WITH (DATA_COMPRESSION = ROW|PAGE)`. **Columnstore** (décision du 2026-11-22) : `CREATE CLUSTERED COLUMNSTORE INDEX [i0] ON … ON [fg]` **dans la même transaction que le `CREATE TABLE`, avant le chargement** ; FastTransfer charge directement dans le columnstore. ArpeMSSQL envoie des sous-lots d'1 000 000 de lignes (`bulk_batch_size`), au-dessus des 102 400 lignes qui vont directement en rowgroups compressés : seule la fin de chaque flux passe par le delta store (vérifié sur SQL Server 2025 : 200 000 lignes chargées en masse dans une table vide avec `i0` → un rowgroup COMPRESSED). Les types qu'un columnstore refuse (text, ntext, image, xml, sql_variant, hierarchyid, geometry, geography, vector — `xml` refusé vérifié) font passer la table en PAGE, avec la raison ; une colonne calculée non persistée est acceptée (vérifié). Si SQL Server refuse malgré tout l'index, la table est recréée en PAGE avant le chargement, avec un avertissement.

**Taille de lot** (les deux assistants, par défaut et par table) : avec une cible `adbc_*`, FastTransfer ignore `--batchsize` ; c'est le driver ArpeMSSQL qui découpe l'`INSERT BULK` (`arpemssql.bulk_batch_size`, 1 000 000 par défaut, 1 à 100 000 000). À la valeur par défaut, la commande reste `--targetserver` / `--targetdatabase` / `--targettrusted` ; sinon la cible passe par `--targetconnectstring`, construit comme FastTransfer le fait (instance nommée telle quelle, sinon hôte et port séparés, `trusted`, `encrypt`, `trust_server_cert`, `app_name=FastRestore`) plus `arpemssql.bulk_batch_size`, que FastTransfer route vers l'instruction d'ingestion. `--targetdatabase` est passé en plus, pour que la base figure dans le contexte des journaux de FastTransfer (le chargement fonctionne sans : vérifié sur 290 lignes, avec et sans l'option). En Columnstore, un lot de moins de 102 400 lignes est signalé (les lignes iraient au delta store).

**Écrasement confirmé** (les deux assistants) : seule une table créée par FastRestore (`FastRestore.Source`) peut être écrasée ; une boîte de dialogue redemande confirmation avant de la supprimer et de la recréer (liste des tables concernées dans l'assistant base).

**Retour arrière à la fin** : *Back* depuis l'écran des résultats revient au nommage, qui est revérifié : les tables qu'on vient de restaurer existent (créées par FastRestore) et demandent *Overwrite* pour être refaites.

En-tête des fenêtres : logo arpe.io (masque du logo peint à la couleur du texte du thème), lien vers https://arpe.io.

La structure vient du catalogue du backup : colonnes stockées avec leur type, colonnes calculées non persistées avec leur définition **du backup** (donc aussi pour une table droppée). La version lue par le driver est comparée au point choisi avant tout chargement.

**Driver** : le moteur liste les tables avec le driver ArpeMSBackup livré avec FastTransfer, qui doit être en 0.4.0 ou plus (catalogue) ; il n'y a pas d'option pour en désigner un autre. Avec un FastTransfer qui embarque un driver plus ancien, la liste échoue avec un message qui demande de mettre FastTransfer à jour.

Où est ce driver : à côté de `FastTransfer.exe` pour un build de développement ; **dans** `FastTransfer.exe` pour une release, publiée en un seul fichier (.NET single-file, 1.1.0-rc0 : 261 Mo, drivers non compressés). FastRestore lit alors le manifeste du bundle (format de l'hôte .NET, version 6) et extrait `arpemsbackup_adbc_driver.dll` dans `%LOCALAPPDATA%\FastRestore\drivers\<id du bundle>\`, sans le réécrire s'il est déjà là à l'identique (`SingleFileBundle`). Le driver n'est pas signé à part : sa confiance vient de la signature de `FastTransfer.exe`, qui couvre le bundle (§ 10). FastTransfer, lui, décompresse tout son contenu dans `%TEMP%\.net\FastTransfer\<id>\` à son premier lancement : près d'une minute quand quatre tables partent en même temps, quelques secondes ensuite.

### 3.3 Règles bloquantes

- *Suivant* (étape Cible) n'est actif que si **aucun** objet `<schema>.<table><suffixe>` n'existe dans la base cible (`sys.objects`, tout type), revérifié juste avant le `CREATE TABLE`.
- Nom ≤ 128 caractères ; caractères du suffixe après expansion : `[A-Za-z0-9_\-$#@]` ; noms toujours échappés (`QUOTENAME`).
- Point de restauration *restaurable* (§ 4.2).
- **FastTransfer** trouvé, version ≥ 1.1.0, signature Authenticode valide, **licence présente et valide** : sinon l'assistant est **bloqué** sur un écran unique :

  > FastRestore a besoin de FastTransfer 1.1 ou plus récent, avec une licence valide.
  > [Obtenir une licence d'essai de FastTransfer](https://arpe.io/get-trial?product=FastTransfer) · [Configurer l'emplacement…]

---

## 4. Points de restauration

### 4.1 Source : `msdb` du serveur local

- `msdb.dbo.backupset` : `type` (`D` full, `I` diff), `is_copy_only`, `backup_set_uuid`, `differential_base_guid`, `database_guid`, `first_lsn`, `last_lsn`, `database_backup_lsn`, `backup_finish_date`, `is_damaged`, `has_incomplete_metadata`, `key_algorithm` / `encryptor_type`, `compressed_backup_size`, `backup_size`, `media_set_id`, `position`.
- `msdb.dbo.backupmediafamily` : `physical_device_name`, `family_sequence_number`, `device_type` (2 = disque).
- Présence de chaque fichier vérifiée **depuis la machine SSMS** (`File.Exists`, taille).

### 4.2 Restaurabilité

| Point | Restaurable si |
|---|---|
| **Full** (copy-only compris) | toutes ses bandes présentes (un miroir complet suffit), `is_damaged = 0`, disque. |
| **Diff** | lui-même restaurable **et** son full de base (`differential_base_guid` = `backup_set_uuid` du full, non copy-only) restaurable. |
| Fichier réécrit | un set plus récent (ordre `backup_set_id` de msdb, qui départage les backups finis dans la même seconde) écrit dans le même fichier à une position ≤ : le fichier ne contient plus ce backup. Un fichier plus ancien que la fin du backup (tolérance 2 min) n'est pas ce backup. |
| Fichier `WITH NOINIT` contenant un full ou diff plus récent de la base | non restaurable tant que **D4** n'est pas livrée (le driver lirait le plus récent). Les logs plus récents ne comptent pas. |
| Fichier contenant aussi une **autre base** (ou une autre lignée) | non restaurable : le driver refuse les fichiers de plusieurs bases. D'où la requête msdb qui lit aussi les sets des autres bases écrits dans nos fichiers. |
| Full et diff dans des répertoires différents | non restaurable tant que **D6** n'est pas livrée. |
| Backup chiffré (`key_algorithm`) ou base **TDE** (`sys.databases.is_encrypted`, msdb n'enregistre pas le TDE) | affiché, non exécutable en J1 : l'étape *Certificat* viendra plus tard. |
| Autre lignée (`database_guid` ≠ celui de la base vivante) | non restaurable. |

Validé sur le msdb réel de l'instance de développement (test `MsdbIntegrationTests`, variable `FASTRESTORE_TEST_SERVER`). Garde-fou d'exécution : avant de créer la table, la date de la version lue par le moteur (`ARPEMSBACKUP:backup_finish_date`) est comparée à celle du point choisi ; un écart arrête tout.

### 4.3 Calendrier + frise de la journée

| Jour | Marque |
|---|---|
| Point le plus récent du jour = **diff** restaurable (full + diff) | **rond vert** |
| Point le plus récent du jour = **full** restaurable | **carré vert** |
| Aucun point restaurable | rien (jour non sélectionnable) |

- Sous le calendrier, une **frise horaire** de la journée sélectionnée montre tous ses points (● diff, ■ full, trait = journal quand *Apply log backups* est coché, § 4.6 ; gris = non restaurable avec la raison en infobulle) ; le plus récent restaurable est présélectionné. La liste détaillée du jour est à droite.
- Le calendrier est un **contrôle maison** (`RestoreCalendarControl`, grille du mois dessinée en code) : le `Calendar` WPF ne se laisse pas adapter au thème sombre. Couleurs du thème SSMS, marqueur vert, jours non restaurables atténués et non cliquables, infobulle listant les points du jour, premier jour de la semaine et noms des jours selon la culture.
- **Repli** prévu si besoin : une **frise chronologique** de tous les backups (zoom jour / semaine / mois), avec les mêmes symboles.

### 4.4 Première lecture d'un backup : progression et annulation

La première lecture d'un backup par le driver l'**indexe** (lecture complète d'un backup compressé : des minutes sur des dizaines de Go), les suivantes ouvrent l'index enregistré en quelques millisecondes.

- Le moteur ouvre d'abord le backup par l'**ABI C d'ADBC** (`AdbcDriverInit`, `DatabaseNew`, `DatabaseSetOption`, `DatabaseInit` sur un thread) et interroge toutes les 500 ms `DatabaseGetOption("adbc.arpemsbackup.progress")` (ArpeMSBackup 0.4.0, conçu pour être lu pendant `DatabaseInit`) ; l'API C# ne le permet pas, `Open` créant et initialisant la base d'un bloc. Chaque relevé part sur stderr (`progress {json}`) ; la session normale s'ouvre ensuite sur l'index enregistré.
- L'assistant affiche le texte de l'opération tout de suite, puis **après 5 s** une barre de progression (octets indexés / total, fichier n de N, temps restant estimé) et un bouton **Cancel**.
- *Cancel* arrête le moteur : le driver écrit son index dans un fichier temporaire, rien de partiel ne reste (vérifié en tuant le moteur en pleine indexation) ; l'assistant revient à l'étape précédente et la lecture suivante recommence l'indexation.

### 4.5 Thème et robustesse de l'interface

- Couleurs : des clés de thème VS (`EnvironmentColors`, `CommonControlsColors`, `VsBrushes`) en `DynamicResource` (`Theme.xaml`) : clair, sombre et bleu suivent SSMS. Deux exceptions, vérifiées sur les vrais thèmes (fichiers `*.pkgdef` de SSMS 20 et 22, capture de SSMS 22 clair) : le bouton principal, les badges et l'icône de base prennent `SystemHighlight` (bleu de la sélection), car `ButtonDefault` est gris dans SSMS 22 clair et dans tous les thèmes de SSMS 20 ; les zones bleu léger (cartes, en-têtes de grille) sont un voile translucide du bleu Windows (`FR.Tint`, `#140078D4`) posé sur le fond du thème, car aucune clé ne donne de bleu léger partout (le fond de l'environnement est celui des fenêtres dans SSMS 22 clair, bleu marine dans le thème bleu de SSMS 20).
- Fenêtres WPF `Window` (et non `DialogWindow`, qui exige les services du shell VS) : non modales, propriétaire = fenêtre principale de SSMS.
- Une erreur WPF sur le thread d'interface fait tomber SSMS. Garde-fous : `XamlBindingTests` (toute liaison bidirectionnelle par défaut déclare son `Mode`), `ThemeKeyTests` (chaque clé de thème existe dans `Microsoft.VisualStudio.Shell.15.0`), et le **test de fumée** `scripts/ui-smoke.ps1` : ouvre les deux assistants hors de SSMS avec un backend simulé, parcourt toutes les étapes (sélection, en-têtes, écrasement, parallélisme, échec d'une table), échoue sur toute exception et enregistre une capture de chaque étape en palette claire et sombre.

### 4.6 Sauvegardes de journal : *Apply log backups*

Demande du 2026-11-29 ; de bout en bout depuis **FastTransfer 1.1.5** (driver ArpeMSBackup 0.8.1, qui applique les journaux), le 2026-11-30. **Désactivé par défaut** : sans la case, rien ne change (points full et diff, `restore_log=false`, § 8.1), quel que soit le FastTransfer installé.

**Écran du calendrier.** Sous le calendrier :

- une **frise horaire** du jour sélectionné (`DayTimelineControl`, 0 h à 24 h, graduée par heure) : ■ full, ● diff, un **trait par sauvegarde de journal** (les heures des `.trn`) ; vert = restaurable, gris = non restaurable (raison en infobulle), point choisi en couleur d'accent avec son heure. Un clic choisit le point restaurable le plus proche ; la liste du jour, à droite, se place dessus ;
- la case **Apply log backups**. Cochée, l'historique est relu avec les journaux : chaque sauvegarde de journal devient un point (▲ dans la liste, sur la frise, et **triangle vert** sur le calendrier quand le dernier point restaurable du jour est un journal). Le jour et le point choisis sont conservés quand ils existent encore. Avec un FastTransfer antérieur à 1.1.5 (`FastTransferInstallation.AppliesLog`), la case est grisée et dit pourquoi.

**Historique.** `msdb.dbo.backupset` de type `L` de la base, avec `first_lsn` et `last_lsn` (lus aussi pour les full et diff) ; les fichiers des journaux entrent dans la requête des media sets, pour voir ce qu'ils contiennent d'autre. Fichiers choisis : `first_lsn` / `last_lsn` de `arpemsbackup.backup_sets` (`vlf:bloc:slot` en décimal, convertis au nombre de msdb : VLF, bloc sur 10 chiffres, slot sur 5).

**Chaîne d'un point journal** (`RestorePointPlanner.LogPoints`). Pour chaque point full ou diff **restaurable**, du plus récent au plus ancien : le journal qui contient la fin de la base (`first_lsn` ≤ `last_lsn` de la base < `last_lsn` du journal), puis celui qui contient la fin du précédent, et ainsi de suite, dans la même lignée (`database_guid`). Un journal prend donc la base la plus récente qui mène à lui (la chaîne la plus courte) ; une base illisible laisse ses journaux à la précédente.

| Journal | État |
|---|---|
| Atteint par une chaîne dont tous les fichiers sont présents | restaurable : « full (ou differential) backup of … + N log backup(s) » |
| Son fichier manque, est réécrit, plus ancien que le backup… | non restaurable, même raison qu'un full |
| Un journal de la chaîne avant lui est illisible | non restaurable (`LogBackupNotRestorable`, avec ce journal et sa raison) ; la chaîne reprend au diff ou full suivant |
| Aucune chaîne ne mène à lui (trou de LSN, journal antérieur au plus ancien backup, LSN inconnus) | non restaurable (`LogChainBroken`) |
| Ses fichiers contiennent une autre base, ou un full / diff plus récent que la base de la chaîne | non restaurable, comme pour un full (le driver lirait autre chose) |
| Ses fichiers (ou ceux de sa base) contiennent un journal **plus récent** de la base (`BACKUP LOG` ajouté au même fichier, `NOINIT` par défaut) | non restaurable (`LaterLogBackupInSameFile`) : le driver applique tous les journaux de la base présents dans les fichiers, le plus récent le serait aussi. Seul le **dernier** journal d'un fichier est un point ; les journaux écrits chacun dans son fichier ne sont pas concernés |
| Les chemins de la chaîne dépassent 24 000 caractères | non restaurable (`TooManyLogBackups`) : ils passent sur la ligne de commande (32 767 caractères sous Windows) |

Les fichiers et tailles d'un point journal ne sont calculés qu'à la demande : les chaînes d'une journée partagent des centaines de fichiers.

**Lecture.** Les fichiers d'un point journal sont donnés au driver par leurs **chemins complets** (`adbc.arpemsbackup.path` = liste séparée par `;`, sans `.file`) : les journaux sont rarement dans le répertoire du full (`LOG\` d'Ola Hallengren). La contrainte D6 (un seul répertoire) ne s'applique donc pas à eux. Le moteur reçoit `--paths` et `--restore-log true` ; FastTransfer reçoit `--sourceconnectstring "adbc.arpemsbackup.path=<chemins>;adbc.arpemsbackup.restore_log=true"`, et `--sourcedatabase` nomme les fichiers de la base (pour son log).

**Driver.** ArpeMSBackup **0.8.1** (FastTransfer 1.1.5) rejoue le journal sur chaque page lue (`restore_log=true`, section 12 de `docs/specs/log-backups.md` du driver) : la table est celle de la fin du dernier journal donné, catalogue compris (table créée, tronquée, reconstruite ou modifiée après le full). Vérifié le 2026-11-30 sur `localhost\SS2025` : les 27 points journal restaurables de msdb lus par le moteur (25 lus, 2 refusés nommément), et un transfert FastTransfer 1.1.5 d'un point journal (table lue avec 199 lignes à la fin du 2ᵉ journal, 200 dans le full ; table tronquée vide).

- Les journaux **antérieurs** à la base présents dans ses fichiers sont ignorés par le driver ; l'ordre des fichiers donnés est indifférent.
- Le driver **refuse nommément** ce qu'il ne sait pas lire à la fin du journal, sans jamais donner une page à moitié rejouée : une transaction encore ouverte à la fin du dernier journal sur la table (ou un `CREATE` / `DROP` / `ALTER` ouvert : c'est alors la liste des tables qui échoue), une table chargée en masse en `BULK_LOGGED`, un journal chiffré sans certificat ou d'une base TDE, un journal manquant (« do not follow one another »). L'erreur du driver est affichée telle quelle ; pour une transaction ouverte, FastRestore ajoute quoi faire (*choose a later log backup…*, `LogSupport.Hint`). Selon le cas elle arrive à la lecture du schéma ou des tables (avant toute création) ou pendant le transfert d'une table (échec de cette table, § 8).
- Un driver **antérieur** (0.8.0, FastTransfer 1.1.4) refuse `restore_log=true` quand des lignes sont demandées : le moteur exécute une requête `TOP 0` dès la lecture du schéma ou de la liste des tables et rend l'erreur `logNotApplied` avant toute création. Ce chemin ne sert plus qu'à une installation incohérente (exécutable 1.1.5 avec un driver plus ancien à côté), la case étant grisée avant 1.1.5.

**Contrôle de ce qui a été lu** (`VersionCheck`, § 4.2). Pour un point journal, le driver rapporte dans le schéma d'une lecture :

- `ARPEMSBACKUP:backup_finish_date` = la fin du **full ou diff de base** (et non du journal) : elle doit être celle de la base de la chaîne ;
- `ARPEMSBACKUP:log_applied_lsn` (0.8.1, `vlf:bloc:slot` en hexadécimal, rendu par le moteur dans `logAppliedLsn`) = le LSN du dernier enregistrement de journal lu. Il doit appartenir au journal choisi : `first_lsn` ≤ LSN < `last_lsn` de msdb (`last_lsn` est l'enregistrement qui suit le dernier). Au-delà, des journaux plus récents ont été appliqués ; en deçà, le journal choisi ne l'a pas été. Dans les deux cas rien n'est restauré. Un driver qui ne le rapporte pas n'est pas contrôlé sur ce point.

Le test d'intégration `Plans_the_log_backups_of_every_database_of_msdb` fait ce contrôle sur chaque point journal restaurable d'un msdb réel quand `FASTRESTORE_TEST_FASTTRANSFER` désigne un FastTransfer.exe 1.1.5 ou plus (moteur compilé).

**Limites.** Pas d'instant à l'intérieur d'un journal (`restore_point=asof:` n'existe pas encore pour les journaux dans le driver). Le rejeu se fait sur un seul thread à l'ouverture, et le journal trié est gardé dans le répertoire d'index (`.msbaklog`) : les ouvertures suivantes des mêmes fichiers (chaque flux de FastTransfer) ne le relisent pas. Sans *Apply log backups*, la sauvegarde d'une base en *accelerated database recovery* montre encore les changements annulés que la base n'avait pas nettoyés (comme avant ; le driver les lit juste avec `restore_log=true` sur le full seul) : FastRestore ne le fait pas, le défaut reste sans journal.
---

## 5. Architecture

```
┌──────────────────────────── SSMS 22 / 21 ───────────────────────────────┐
│  FastRestore.Vsix  (une seule VSIX, InstallationTarget SSMS 21-22)       │
│     • accès Object Explorer par réflexion (SsmsApi), sans compiler      │
│       contre SSMS ; mêmes noms pour SSMS 21 et 22                       │
│     • connexion du nœud (SqlConnectionInfo)                             │
│  FastRestore.UI  (WPF, MVVM, thème VS)                                   │
│  FastRestore.Core                                                       │
│     • msdb, restaurabilité, DDL, commandes, validation des noms          │
└───────────────┬─────────────────────────────────────────────────────────┘
                │ processus fils, JSON sur stdin/stdout (contrat versionné)
┌───────────────▼─────────────────────────────────────────────────────────┐
│ FastRestore.Engine.exe (net472, x64, open source, dans la VSIX)          │
│   • tables : liste + statistiques d'un backup au point choisi            │
│   • schema : colonnes, index cluster, compression d'une table            │
│   (charge le driver ArpeMSBackup livré avec FastTransfer)               │
└───────────────┬─────────────────────────────────────────────────────────┘
                │ processus fils, un par table
┌───────────────▼─────────────────────────────────────────────────────────┐
│ FastTransfer.exe ≥ 1.1 (commercial, installé par l'utilisateur)         │
│   backup_mssql ──► adbc_mssql (--loadmode Truncate, --mapmethod Name)    │
└─────────────────────────────────────────────────────────────────────────┘
```

### 5.1 Pourquoi un moteur hors processus (même en 64 bits)

- Un plantage du code natif (backup corrompu…) ne fait pas tomber SSMS.
- Aucun conflit d'assemblies (Apache.Arrow, System.Memory…) avec SSMS et ses autres extensions.
- La VSIX ne contient que du code managé open source ; le driver commercial n'est chargé que hors de SSMS, depuis l'installation de FastTransfer (ou extrait de son exe single-file).
- Le moteur est testable et utilisable seul (`FastRestore.Engine.exe tables --dir … --files …`).

### 5.2 Briques réutilisées

| Besoin | Composant |
|---|---|
| Fenêtres, thèmes, commandes | SDK Visual Studio, `DialogWindow`, `EnvironmentColors` ; [Community.VisualStudio.Toolkit](https://github.com/VsixCommunity/Community.VisualStudio.Toolkit) si validé au jalon 0 |
| MVVM | base minimale maison (`ObservableObject`, `RelayCommand`) : aucune bibliothèque de plus chargée dans SSMS |
| Calendrier, frise, grilles | contrôles WPF standard (`Calendar`, `DataGrid`, `ItemsControl`) stylés |
| DDL, existence d'objets, connexion à une autre instance | **SMO** et **Microsoft.Data.SqlClient** déjà chargés par SSMS |
| Lecture ADBC (moteur) | `Apache.Arrow.Adbc` C# (Apache-2.0, netstandard2.0), driver chargé depuis l'installation de FastTransfer ; JSON par `DataContractJsonSerializer` des deux côtés |
| Mises à jour | flux VSIX (§ 11) |

Pas de suite de contrôles commerciale (Telerik, DevExpress…) : licence incompatible avec l'open source et risque de conflits dans SSMS.

---

## 6. Structure de la table restaurée

### 6.1 Règle générale

La structure vient **toujours du backup** au point choisi, même si la table existe encore (décision Q6). Si la
table vivante a une structure différente, l'assistant affiche le **diff des colonnes** à titre d'information.

| Élément | Règle |
|---|---|
| Colonnes, types, nullabilité | backup (`GetTableSchema` + `ARPEMSBACKUP:type`, disponible aujourd'hui) |
| Collation | backup (D2) ; en attendant, collation de la table vivante si elle existe, sinon collation par défaut de la base cible, avec avertissement |
| `IDENTITY` | colonne créée **sans** propriété identity (valeurs conservées) |
| Colonnes calculées persistées | stockées dans le backup : rendues par le driver avec leurs valeurs, créées comme colonnes ordinaires |
| Colonnes calculées **non persistées** | absentes des pages de données, donc du backup. Recréées à leur position d'origine avec la définition de la **table vivante** (`sys.computed_columns`). FastTransfer les ignore au chargement (avertissement « no source column »), vérifié sur `HumanResources.Employee.OrganizationLevel`. Si la création échoue (expression utilisant une colonne absente du backup…), la table est créée sans elles, avec un avertissement. Table droppée : définition attendue de D2 |
| `rowversion` | `binary(8)` |
| Tables temporelles | colonnes de période en `datetime2` ordinaires, sans versioning |
| `json`, `vector(n, float16)`, FILESTREAM | exclues via `--query SELECT col, … FROM …` si *Exclure les colonnes non supportées* est coché ; sinon table non restaurable |
| Always Encrypted | données copiées chiffrées, avertissement |

### 6.2 Options avancées

| Option | Valeurs | Défaut |
|---|---|---|
| Structure | **Heap** · **Index cluster de la table d'origine** · **Columnstore cluster** | Heap |
| Compression (heap / cluster) | `NONE` · `ROW` · `PAGE` · *comme l'origine* | *comme l'origine* |
| Compression columnstore | `COLUMNSTORE` · `COLUMNSTORE_ARCHIVE` | `COLUMNSTORE` |
| Moment de création de l'index | **après** le chargement · avant | après |
| PK cluster d'origine | **index cluster unique** · contrainte PK renommée `<pk><suffixe>` | index unique |
| Partitionnement | non partitionné · même schéma de partition (s'il existe dans la base cible) | non partitionné |
| Filegroup | filegroups de la base cible | défaut |

- *Index cluster d'origine* et *comme l'origine* : lus **dans le backup** (D2). En attendant D2 : lus sur la table vivante si elle existe et que toutes les colonnes de la clé existent dans la structure du backup ; sinon option grisée.

### 6.3 Exécution

| Option | Défaut |
|---|---|
| Méthode parallèle | `Physical` si lignes ≥ 1 000 000, sinon `None` |
| `--degree` | `-2` (cœurs / 2) |
| Tables en parallèle (UC2) | 1 |
| Échec d'une table | continuer les suivantes |
| Supprimer la table créée si son transfert échoue | oui |
| Journaux / niveau | `%LOCALAPPDATA%\FastRestore\logs`, `Information` |

---

## 7. Nom cible et suffixe

- Suffixe par défaut : **`_restore_{yyyyMMdd}`**, où la date est celle du **point de restauration** (fin du backup lu), pas la date du jour.
- Jetons : `{yyyyMMdd}`, `{HHmm}`, `{yyyyMMdd_HHmm}` ; texte libre autour.
- Deux points du même jour donnent le même nom : le second est refusé par la règle d'unicité, et l'assistant suggère d'ajouter `{HHmm}`.

---

## 8. Exécution

### 8.1 Commande générée (par table)

```powershell
& "C:\Program Files\FastTransfer\FastTransfer.exe" `
  --sourceconnectiontype "backup_mssql" `
  --sourceserver "D:\Backups\SALES" `
  --sourcedatabase "SALES_FULL_20261115_010000.bak;SALES_DIFF_20261120_010000.bak" `
  --sourceschema "dbo" `
  --sourcetable "Orders" `
  --targetconnectiontype "adbc_mssql" `
  --targetserver "sqlprod01" `
  --targettrusted `
  --targetdatabase "SALES" `
  --targetschema "dbo" `
  --targettable "Orders_restore_20261120" `
  --loadmode "Truncate" `
  --mapmethod "Name" `
  --method "Physical" `
  --degree -2 `
  --runid "FR-3f9c2a1b" `
  --license "C:\Program Files\FastTransfer\FastTransfer.lic" `
  --nobanner `
  --settingsfile "%LOCALAPPDATA%\FastRestore\logs\FastRestore_FastTransfer_Settings.json"
```

- `--runid` = `FR-` + 8 chiffres hexadécimaux (nouveau GUID), différent pour chaque table restaurée ; il nomme aussi le log : `FastRestore_<base cible>_<schéma>.<table>_<runid>.log` dans `%LOCALAPPDATA%\FastRestore\logs`.
- `--settingsfile` : un fichier de réglages Serilog écrit par l'extension, console seule, une ligne courte par événement (`{Timestamp:HH:mm:ss} {Level:u3} {Message:lj}`, par exemple `15:12:30 INF Provided Run ID : FR-12d3fa9e`) au lieu de la ligne par défaut de FastTransfer (date et fuseau, application, run id, niveau, table cible) qui cachait le message dans le log de l'assistant. Les lignes de FastRestore reçoivent l'heure ; celles de FastTransfer l'ont déjà.

- `--sourcedatabase` = liste explicite (full + bandes + diff + bandes).
- `--license` toujours explicite ; répertoire de travail = un répertoire de l'extension (jamais celui de l'utilisateur).
- Jamais `FASTTRANSFER_BACKUP_RESTORE_MODE=best_effort` (lirait une version plus ancienne sans le dire).
- **Journaux jamais appliqués par défaut** (FastTransfer 1.1.4, driver ArpeMSBackup 0.8.0, et suivants) : le driver lit les sauvegardes de journal (`read_mode` = `changes`, `net_changes`, `deletes`), les applique à l'état d'une table sur demande depuis 0.8.1 (`restore_log=true`), et le fera un jour par défaut quand `adbc.arpemsbackup.restore_log` n'est pas fixé. Or les fichiers d'un point de restauration peuvent contenir des journaux (fichier écrit `WITH NOINIT`), et un point reste la fin d'un full ou d'un diff. FastRestore fixe donc `restore_log=false` :
  - le moteur reçoit `--restore-log false` quand FastTransfer est en 1.1.4 ou plus ; si le driver refuse l'option qu'il ne connaît pas (driver antérieur à 0.8.0, qui n'applique de toute façon aucun journal), le moteur relit sans elle et le dit dans son résultat (`logKeptOut`) ;
  - quand le driver a pris l'option, FastTransfer la reçoit aussi : il n'a ni paramètre ni variable d'environnement pour elle, la source passe alors par `--sourceconnectstring "adbc.arpemsbackup.path=<répertoire>;adbc.arpemsbackup.file=<fichiers>;adbc.arpemsbackup.restore_log=false"` à la place de `--sourceserver` (FastTransfer refuse les deux ensemble) ; `--sourcedatabase` reste, pour son log ;
  - fichiers choisis (*FastRestore Tables from BackupSet...*) : les sets de journal que liste le driver ne donnent aucun point de restauration, et l'écran des fichiers dit combien sont laissés de côté ;
  - point **journal** (*Apply log backups*, § 4.6, FastTransfer 1.1.5 ou plus) : `restore_log=true`, fichiers par chemins complets. C'est le seul cas où un journal est appliqué.
- `--loadmode Truncate` n'est utilisé que sur une table **créée par l'extension dans la même exécution** : une table que l'extension n'a pas créée n'est jamais tronquée.

### 8.2 Séquence par table

1. Revalider que le nom cible n'existe pas.
2. Moteur `schema` : la table existe dans le backup au point choisi ; colonnes, index, compression.
3. `CREATE TABLE` (heap) ; propriété étendue `FastRestore.Source` (point, fichiers, date, utilisateur).
4. FastTransfer ; suivi de la progression.
5. Succès : index cluster / columnstore si demandé après chargement.
6. Contrôles : lignes chargées = lignes du backup (D1) ; `restore_point.effective` = point demandé ; écart = erreur ou avertissement.
7. Échec : suppression de la table (option), log conservé.

### 8.3 Progression et suivi

Fenêtre non modale (SSMS reste utilisable) et volet *Output › FastRestore*.

| Phase | Source de la progression | Affichage |
|---|---|---|
| Indexation du backup (premier accès) | driver (D3) relayé par FastTransfer (D7) | % des octets du backup |
| Transfert | FastTransfer (D7) : lignes écrites / lignes attendues (D1, D3) | % + lignes/s + temps restant |
| Création de l'index | `sys.dm_exec_requests` (indéterminé si absent) | barre indéterminée + durée |

Sans D3/D7 : barre indéterminée, durée écoulée, dernier message du log. **Annuler** : Ctrl+C sur FastTransfer, kill après délai, nettoyage. Rapport final : lignes, durées, logs, bouton *Afficher dans l'Object Explorer*.

---

## 9. Connexions et droits

### 9.1 Source des métadonnées

Instance du nœud Object Explorer, avec sa connexion (Windows ou SQL).

### 9.2 Cible

- Par défaut : instance et base du nœud.
- **Autre base** de la même instance : liste déroulante.
- **Autre instance** : champ serveur + authentification **Windows** ou **SQL** (v1), puis liste des bases ; les connexions déjà ouvertes dans l'Object Explorer sont proposées.
- Windows → `--targettrusted`. SQL → login + mot de passe transmis à FastTransfer hors ligne de commande (D5). Tant que D5 n'existe pas, la connexion SQL est **désactivée** pour la cible (pas de mot de passe dans la liste des processus).

### 9.3 Droits vérifiés au lancement

| Où | Droit |
|---|---|
| `msdb` (serveur du nœud) | `SELECT` sur `backupset`, `backupmediafamily` |
| Base cible | `CREATE TABLE`, `ALTER` sur le schéma, `INSERT`, `ALTER` sur la table (index) |
| Fichiers | lecture des `.bak` par le compte Windows qui exécute SSMS |
| Backups chiffrés / TDE | lecture du fichier de clé privée |

---

## 10. Sécurité

- **Aucun binaire commercial dans la VSIX.** FastTransfer est localisé par : page d'options, variable `FASTTRANSFER_HOME`, emplacements d'installation standard (pas le `PATH` ni le répertoire courant).
- Avant chaque lancement : **signature Authenticode** de `FastTransfer.exe` et version ≥ 1.1.0. L'éditeur n'est pas paramétrable : l'organisation (`O=`) du certificat doit être exactement **Architecture & Performance** (pas un sujet qui contient seulement ce nom). Seule option : autoriser un FastTransfer non signé, pour les builds de développement ; un exe signé par quelqu'un d'autre reste refusé. Le driver chargé par le moteur vient de ce `FastTransfer.exe` (à côté, ou extrait du bundle signé, § 4).
- **Secrets** : jamais sur la ligne de commande, dans les logs, les scripts générés ni la configuration ; mot de passe du certificat protégé par DPAPI utilisateur s'il est mémorisé.
- **Injection SQL** : identifiants via `QUOTENAME`, valeurs paramétrées.
- **Rien de destructif sur l'existant** : pas de `DROP` / `TRUNCATE` sur un objet que l'extension n'a pas créé.
- **Aucun appel réseau** hors SQL Server et fichiers ; pas de télémétrie. Seule exception, opt-in : vérification de mise à jour sur GitHub Releases.
- Chaîne de build : assemblies signées, VSIX non signée (§ 11.1), SBOM CycloneDX, provenance SLSA, CodeQL, Dependabot, versions épinglées.
- README et *À propos* : l'extension est sous **Apache-2.0** ; FastTransfer et les drivers ADBC sont des **composants commerciaux sous licence séparée**, non inclus.

---

## 11. Distribution et mises à jour

| Canal | Usage |
|---|---|
| GitHub Releases `aetperf/SSMS-FastRestore` | VSIX (SSMS 21/22, assemblies signées, paquet non signé) et zip (SSMS 20, fichiers signés), notes de version, `SHA256SUMS` |
| [SSMS Extension Gallery](https://erikej.github.io/SsmsExtensions/) | découvrabilité tant qu'il n'y a pas de marketplace officielle |
| Flux Atom de galerie (Open VSIX Gallery ou flux arpe-io) | mises à jour automatiques via *Extensions › Gérer* de SSMS 21/22 |
| Marketplace officielle SSMS | dès son ouverture |

### 11.1 Signature de code

| Option | Coût | Éditeur affiché | Points d'attention |
|---|---|---|---|
| [SignPath Foundation](https://signpath.org/) (programme open source) | gratuit | « SignPath Foundation » | build entièrement automatisé depuis le dépôt public, licence OSI, MFA obligatoire, mention « Free code signing provided by SignPath.io, certificate by SignPath Foundation ». Ses conditions excluent les composants propriétaires **dans le projet** : à confirmer avec SignPath qu'une simple dépendance d'exécution vers FastTransfer (non distribué) est acceptée. Support des VSIX à vérifier. |
| Certificat d'ARPE (celui qui signe déjà FastTransfer, ou Azure Artifact Signing) | coût d'ARPE, faible | « ARPE » | cohérent avec la signature de FastTransfer vérifiée par l'extension ; aucune condition sur la nature du projet |

**Décision : certificat d'ARPE**, d'où le dépôt sur l'organisation `aetperf`, qui porte les informations de signature.

**Releases** (`.github/workflows/release.yml`, 2026-11-24), déclenchées par un tag :

- `vX.Y.Z-rcN` : *preview release* (pré-version GitHub), depuis un commit de `main` (ou de `release`) ;
- `vX.Y.Z` : release définitive, **uniquement** depuis un commit de la branche `release` (le workflow le vérifie) ; `main` y est fusionnée par PR (la CI tourne aussi sur les PR vers `release`).

La version de la VSIX est `X.Y.Z.<numéro du run>` : elle croît à chaque run, une release s'installe donc par-dessus ses previews. Signature, avec les secrets d'organisation `SSL_ESIGNER_*` (SSL.com eSigner, certificat d'Architecture & Performance, comme FastTransfer) :

1. nos assemblies (les deux générations), `FastRestore.Engine.exe` et `install-ssms20.ps1` : Authenticode par CodeSignTool (`sslcom/esigner-codesign`, `batch_sign`, un seul OTP), signatures vérifiées (organisation exacte) ; les assemblies tierces du moteur gardent leurs signatures ;
2. la `.vsix` elle-même n'est **pas signée** (décision du 2026-11-24). Sa signature OPC passe par eSigner CKA + `OpenVsixSignTool`, qui font signer à eSigner une empreinte (celle du XML de signature, pas du fichier) que l'antivirus d'eSigner (*malware blocker*) n'a pas analysée : « hash needs to be scanned first before submitting for signing », puis « Bad Key » (runs `v0.1.0-rc1` et `rc2`). L'antivirus reste activé sur le certificat, qui signe aussi FastTransfer et FastBCP ; SSL.com recommande de le désactiver pour les `.msix`, pour la même raison. Les DLL signées remplacent les originales dans la `.vsix` (son `manifest.json` ne contient pas d'empreintes de fichiers) : le code chargé par SSMS est signé, seul le paquet ne l'est pas.

Fichiers de la release : `FastRestore-<version>.vsix`, `FastRestore-ssms20-<version>.zip` (le dossier de l'extension, `install-ssms20.ps1` signé, qui prend le dossier voisin et débloque les fichiers téléchargés), `SHA256SUMS`. L'environnement GitHub `release` permet d'exiger une approbation avant chaque signature.

---

## 12. Structure du dépôt

```
src/
  FastRestore.Core/            netstandard2.0 : nœud OE (URN), msdb, règles, DDL, commandes, validation
  FastRestore.UI/              net472 WPF : assistant, calendrier, frise (thème VS)
  FastRestore.Engine/          net472 x64 (présent partout où SSMS tourne) : schema via ADBC, contrat JSON
  FastRestore.Vsix/            net472 : package, manifeste, menus OE, accès SSMS par réflexion ; une seule VSIX
scripts/
  build.ps1                    MSBuild de VS (vswhere) + tests ; artifacts\FastRestore.Vsix.vsix
  install-local.ps1            VSIXInstaller de SSMS 22, instance SSMS uniquement
tests/
  FastRestore.Core.Tests/      restaurabilité (msdb simulés), DDL, noms, suffixes
  FastRestore.Engine.Tests/    sur des .bak de test
  Integration/                 SQL Server en conteneur : backups full/diff, restauration bout à bout
docs/
```

- **Une seule VSIX, sans référence aux assemblies de SSMS à la compilation.** `SqlWorkbench.Interfaces.dll` n'existe pas en paquet NuGet et ne peut pas être copiée dans le dépôt ; installer SSMS sur un runner CI serait trop lourd. L'extension atteint donc par réflexion, dans les assemblies chargées par SSMS, les quelques membres qu'elle utilise, listés dans `Core/SsmsContract.cs`, et résolus une fois au démarrage (`SsmsApi`). Un membre introuvable est journalisé et les menus restent désactivés. Les mêmes noms servent pour SSMS 21 et 22 : pas d'adaptateur par version.
- **Tests de contrat** (`SsmsContractTests`, `MetadataLoadContext`) : vérifient chaque membre contre l'installation SSMS locale, sans la charger ; sautés quand SSMS est absent (CI). À relancer après chaque mise à jour de SSMS.
- Requêtes SQL : le `Microsoft.Data.SqlClient` chargé par SSMS, créé par réflexion et utilisé via `System.Data.Common.DbConnection`, à partir de la chaîne de connexion du nœud (`SqlConnectionInfo.ConnectionString`, jamais journalisée).
- Le menu contextuel passe par la propriété non publique `Tree` du service Object Explorer (le `TreeView` WinForms) et son événement `ContextMenuStripChanged`, comme [SSMS Object Explorer Menu](https://github.com/brink-daniel/ssms-object-explorer-menu). Le nœud est identifié par son URN (`NavigationContext`), sa connexion par `INodeContext.Connection` (`SqlConnectionInfo`). Une seule entrée, directe (*FastRestore Table from Backups…* ou *FastRestore Tables from Backups…*), dont l'icône est le logo A&P (blanc, embarqué) utilisé comme masque et peint dans la couleur du texte du menu.
- **Options** : *Tools › Options › FastRestore* (FastTransfer.exe, licence, FastTransfer non signé autorisé). La page (`DialogPage`) les range dans le *Settings Manager* de SSMS, sous `FastRestore.Vsix.OptionsPage.<propriété>` (`ApplicationPrivateSettings` du registre privé). SSMS 22 les affiche dans ses propres options (Unified Settings) et non derrière un lien vers l'ancienne page : `FastRestore.registration.json`, enregistré par `ProvideSettingsManifest`, les déclare, chacun synchronisé avec ce nom (`migration.pass`, store `SettingsManager`) ; la page est marquée `IsInUnifiedSettings`, ce qui la retire de l'ancien dialogue. Le bouton *FastRestore options…* ouvre donc les options de SSMS 22 à la catégorie `fastRestore.general` (`IVsUnifiedSettingsUiController2.ShowUnifiedSettingsDialog`, interne au shell, atteint par réflexion ; à défaut, l'ancien dialogue). SSMS 20 garde la page classique. Les assistants relisent les options à chaque ouverture.
- Interface en **anglais** ; localisation française ensuite (ressources).

CI GitHub Actions (`.github/workflows/ci.yml`) : un seul job `windows-latest`, sans SSMS : build de la VSIX non signée + tests unitaires (contrat sautés), artefact conservé 7 jours ; déclenché par les push sur `main` et les PR vers `main` touchant `src/`, `tests/`, les scripts ou la configuration de build ; la documentation seule ne déclenche rien. Plus tard : intégration et signature sur tag.

---

## 13. Dépendances sur les composants commerciaux

| # | Composant | Évolution | Débloque | Issue |
|---|---|---|---|---|
| **D1** | ArpeMSBackup | Lister schémas / tables / colonnes (`GetObjects`) + **statistiques par table** : lignes, réservé, données, index, inutilisé, partitions, type (heap / cluster / columnstore) | UC2, contrôle des lignes, % de progression | [ArpeMSBackup#68](https://github.com/aetperf/ArpeMSBackup/issues/68) |
| **D2** | ArpeMSBackup | Métadonnées de structure : index (cluster, clés, ordre, unicité, PK, columnstore), compression par partition, schéma / fonction de partition, identity, colonnes calculées, collation | Index cluster et compression d'origine pour une table droppée, collation | [ArpeMSBackup#69](https://github.com/aetperf/ArpeMSBackup/issues/69) |
| **D3** | ArpeMSBackup | Progression : indexation du backup (octets lus / total) et lignes attendues / lues par flux | Barre de progression | [ArpeMSBackup#70](https://github.com/aetperf/ArpeMSBackup/issues/70) |
| **D4** | ArpeMSBackup + FastTransfer | `restore_point` = un **backup set précis** (`backup_set_uuid`), accepté aussi par `FASTTRANSFER_BACKUP_RESTORE_POINT` | Fichiers `WITH NOINIT` ; garantie du point lu | [ArpeMSBackup#71](https://github.com/aetperf/ArpeMSBackup/issues/71), [FastTransfert#131](https://github.com/aetperf/FastTransfert/issues/131) |
| **D5** | FastTransfer | Secrets hors ligne de commande (variable d'environnement nommée ou stdin) | Cible en authentification SQL ; mot de passe du certificat | [FastTransfert#132](https://github.com/aetperf/FastTransfert/issues/132) |
| **D6** | FastTransfer | `backup_mssql` : chemins complets dans `--sourcedatabase` (fichiers de plusieurs répertoires), comme `backup_rman` | Structures `FULL\` / `DIFF\` séparées | [FastTransfert#133](https://github.com/aetperf/FastTransfert/issues/133) |
| **D7** | FastTransfer | Progression lisible par programme (JSON lines sur stderr ou fichier) : phase, lignes, total attendu, octets indexés | Barre de progression | [FastTransfert#134](https://github.com/aetperf/FastTransfert/issues/134) |
| **D8** | FastTransfer | Vérifier une licence sans transfert (`--checklicense`, sortie JSON : produit, bloc ADBC, expiration) | Blocage propre de l'assistant | [FastTransfert#135](https://github.com/aetperf/FastTransfert/issues/135) |

---

## 14. Jalons

| Jalon | Contenu | Dépend de |
|---|---|---|
| **J0 – Prototype de faisabilité** | VSIX SSMS 22 : entrée de menu sur les nœuds Table et Base, lecture de la connexion du nœud, fenêtre WPF thémée ; même chose sous SSMS 21 | — |
| **J1 – UC1 minimal** | msdb + calendrier/frise, table existante, structure depuis le backup, heap, cible même base, Windows, exécution FastTransfer, barre indéterminée. Options : emplacement de FastTransfer et de la licence, FastTransfer non signé autorisé (builds de développement), éditeur attendu. Un nœud *base* affiche pour l'instant un message (UC2 attend D1) | — |
| **J2 – Options** | index cluster d'origine (table vivante), compression, columnstore, autre base / instance, script généré, suffixes à jetons | — |
| **J3 – UC2** | liste des tables + statistiques, tables droppées, sélection multiple, nommage en tableau avec écrasement, restaurations en parallèle — **livré** (driver 0.4.0) | D1 ✔ |
| **J4 – Fiabilité** | backup set précis, progression réelle, authentification SQL, dossiers séparés, contrôle de licence | D3, D4, D5, D6, D7, D8 |
| **J5 – Structure complète** | index / compression / collation des tables droppées depuis le backup | D2 |
| **J6 – Publication** | signature, galerie, flux de mise à jour | — |

---

## 15. Décisions

| # | Sujet | Décision (2026-11-21) |
|---|---|---|
| Q1 | Versions de SSMS | 22, 21 et 20 (SSMS 20 : build 32 bits dédiée, installée par copie, 2026-11-22) |
| Q2 | Où tourne FastTransfer | sur la machine SSMS ; usage prévu sur le serveur ; avertissement sinon (§ 1.2) |
| Q3 | Correspondance de chemins | aucune |
| Q4 | Calendrier | calendrier + frise de la journée ; repli sur une frise globale si le calendrier pose problème |
| Q5 | Évolutions des drivers / FastTransfer | envisageables : issues à ouvrir ; ajouter les statistiques de tables et la progression |
| Q6 | Dérive de schéma | structure du backup |
| Q7 | Cible | même base, autre base ou autre instance |
| Q8 | Authentification | Windows et SQL en v1 |
| Q9 | Groupes de disponibilité | `msdb` du serveur local uniquement |
| Q10 | Suffixe | `_restore_{yyyyMMdd}` (date du point de restauration) |
| Q11 | Licence de l'extension | Apache-2.0 ; signature : § 11.1 |
| Q12 | Licence FastTransfer absente | blocage + lien https://arpe.io/get-trial?product=FastTransfer |
