> ⚠️ **Avertissement** : projet non officiel, indépendant et non affilié à France Student. Il est fourni tel quel, sans garantie, à utiliser à vos propres risques et dans le respect des conditions d'utilisation des services concernés.

# AF-WORK

Client Windows non officiel pour l'IA France Student, avec deux modes :

- **Work** : documents, fiches, synthèses, rangement de fichiers.
- **Code** : lire, modifier, exécuter et tester un projet.

L'interface est sombre, aux teintes violettes.

## Installer

| Fichier | Taille | Prérequis |
|---|---|---|
| `dist\AF-WORK-Setup-0.4.0.exe` | 59 Mo | aucun : installeur sans droits admin, raccourci, désinstallation |
| `publish\AF-WORK.exe` | 64 Mo | aucun : exécutable autonome |
| `publish-light\AF-WORK.exe` | 1,5 Mo | runtime .NET 8 Desktop (`winget install Microsoft.DotNet.DesktopRuntime.8`) |

## Fonctions

### Conversation
- **Réponses mises en forme en direct** : titres, listes et code s'affichent au fur et à mesure.
- **Pièces jointes** : bouton 📎, glisser-déposer, ou Ctrl+V pour une image. Formats : PDF, images, documents Office, texte, code. Jusqu'à 10 fichiers de 25 Mo.
- **Mentions `@fichier`** : tape `@` pour choisir un fichier du dossier de travail ; l'IA le lira.
- **Commandes `/`** des plugins.
- **Bibliothèque de prompts** : prompts fournis par défaut ; tu peux aussi enregistrer les tiens.
- **Recherche web** : un bouton 🌐 l'active pour le message suivant.
- **Dictée vocale** : bouton 🎤, qui ouvre la dictée Windows.
- **Mode Plan** : après la réponse, un bouton « Exécuter ce plan » lance l'application du plan.
- **Jauge de contexte** : un anneau montre le remplissage, avec le détail par catégorie. On peut **compacter** la conversation pour résumer l'historique.
- **Reprise après coupure réseau** : l'app se rattache à la génération en cours, sans relancer le modèle. Les erreurs serveur passagères sont relancées automatiquement.
- **Longues conversations** : les 60 derniers éléments s'affichent, les plus anciens se chargent à la demande.

### Panneau de droite (Ctrl+J)
- **Modifications** : les fichiers modifiés pendant la session, avec leur diff.
- **Git** :
  - branche en cours et fichiers modifiés, avec le diff de chacun ;
  - commit avec un message proposé, nouvelle branche ;
  - initialisation d'un dépôt.
- **Terminal** : PowerShell dans le dossier de travail. Les commandes tapées ici ne passent pas par l'IA.
- **Restauration** : chaque tâche qui modifie des fichiers crée un point de restauration. « Annuler » remet les fichiers dans leur état d'avant et supprime ceux que la tâche a créés. Les commandes exécutées ne sont pas annulées.

### Compte
- **Plusieurs comptes**, avec changement à la volée.
- **Projets France Student** : leurs instructions s'appliquent aux nouvelles sessions.
- **Statistiques** : tokens consommés sur 7 jours (bouton 📊 dans la carte Budget).
- **Recherche** dans le contenu des conversations du compte (Ctrl+K). On peut aussi **ouvrir dans AF-WORK une conversation du site**.
- **Skills du compte** : importés en plugin local (Extensions > Plugins).
- **Reprise automatique** quand le quota se réinitialise. Il n'y a pas de bascule entre comptes.

### Sécurité (Paramètres > Sécurité)
- **Dossiers protégés** : Windows, Program Files, ProgramData, AppData, .ssh par défaut. L'IA ne peut ni y écrire ni y lancer de commande, **même en Bypass**.
- **Suppressions** : `Remove-Item`, `del`, `git clean`… demandent toujours confirmation (option activée par défaut).
- **Injection de prompt** : un avertissement s'affiche quand un fichier lu contient des instructions destinées à l'IA, et le modèle est prévenu.
- **Exécution isolée** (expérimental) : les commandes tournent avec une intégrité Windows basse et ne peuvent écrire que dans le dossier de travail.
- **Secrets MCP** : jetons, clés, mots de passe et en-têtes Authorization sont chiffrés dans `mcp.json` (DPAPI, ton compte Windows).

### Application
- **Zone de notification** : une tâche en cours continue si tu fermes la fenêtre. Notifications Windows à la fin d'une tâche et pour les avertissements.
- **Export** d'une conversation en Markdown, ou en page web imprimable en PDF.
- **Mises à jour** : renseigne un dépôt GitHub dans Paramètres > Mises à jour. L'app propose alors l'installeur de la dernière release.

## Raccourcis

| Touches | Action |
|---|---|
| Entrée / Maj+Entrée | envoyer / nouvelle ligne |
| Ctrl+N | nouvelle session |
| Ctrl+K | rechercher |
| Ctrl+B | barre latérale |
| Ctrl+J | panneau de droite |
| Ctrl+, | paramètres |
| Ctrl+Maj+A | comptes |
| Ctrl+Maj+E | extensions |
| Échap | arrêter la tâche |
| `@` / `/` | mentionner un fichier / commande de plugin |

## Construire

```powershell
.\build.ps1 -Test     # tests (142) puis exe autonome dans publish\
.\build.ps1 -Light    # exe léger dans publish-light\
.\build.ps1 -Installer       # + installeur dans dist\ (Inno Setup 6)
.\build.ps1 -Installer -Sign -Pfx certificat.pfx -Password ...   # signature (signtool, SDK Windows)
```

- Les modes de test (`--selftest`, `--mainshot`, `--logintest`) ne sont compilés que dans les builds de développement. Ils sont absents des versions publiées.
- **Signature** : sans certificat de signature de code, Windows SmartScreen affiche « Éditeur inconnu » au premier lancement.

## Données

Elles sont dans `%APPDATA%\AF-WORK` :
- réglages, sessions, comptes ;
- `mcp.json` et `plugins\` ;
- `checkpoints\` (points de restauration) ;
- `changes.jsonl` (journal des actions de l'IA).

La session de connexion est dans `%LOCALAPPDATA%\AF-WORK\WebView2`, chiffrée par Windows.

La désinstallation conserve ces données.
