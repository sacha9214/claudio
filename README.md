# Claudio

**Claudio est un assistant qui pilote ton ordinateur à la voix avec Claude.** Tu parles ou tu écris ; il regarde l'écran, clique, tape, utilise les raccourcis et les menus, puis te répond en une phrase.

- **macOS** : version native en Swift (`mac/`), testée tous les jours.
- **Windows** : portage en C# / .NET 8 (`windows/`). Il compile et passe ses tests, mais n'a pas encore été lancé sur un vrai PC Windows. Les retours sont bienvenus.

> Projet personnel et open source, **non officiel**. Il n'est affilié ni à Anthropic ni à OpenAI.
> Il s'inspire de l'expérience « contrôle de l'ordinateur » de Skydive (ChatGPT), recodée de zéro sur l'API Claude.

*English summary at the bottom.*

## Ce qu'il sait faire

- **Voix en continu** (reconnaissance sur l'appareil). Tu peux continuer à parler pendant qu'il agit : « ouvre Chrome… et va sur Gmail ». Les corrections sont prises en compte en cours de route (« non, plutôt 25 × 8 »).
- **Rapide** : une action simple prend environ 1 s, un clic de test de réaction environ 0,8 s. Il démarre avec Claude Haiku 5.5 et passe automatiquement sur Claude Sonnet 5.5 quand ça coince.
- **Il voit et comprend l'interface** :
  - capture d'écran en continu ;
  - lecture de l'Accessibilité (UI Automation sous Windows), y compris le contenu des pages web ;
  - clic sur un bouton par son nom, sans viser ;
  - menus, raccourcis réels du système, presse-papiers, texte sélectionné (« traduis ça »).
- **Il montre** : flèches, cercles et étiquettes à l'écran (« montre-moi où est… »), sans cliquer.
- **Mémoire** : il retient tes préférences entre les sessions.
- **Tu gardes la main** :
  - si tu touches la souris, il fait une pause puis reprend ;
  - Échap ×2 ou ⌘⇧. (Ctrl+Maj+. sous Windows) l'arrêtent tout de suite.
- **Garde-fous vérifiés dans le code**, pas seulement demandés au modèle :
  - jamais de frappe dans un champ mot de passe ;
  - validation obligatoire avant d'envoyer, supprimer, acheter ou publier ;
  - « sans cliquer » veut vraiment dire sans cliquer ;
  - le texte affiché à l'écran n'est jamais pris pour une instruction.

## Installation pas à pas (Windows)

> Le portage Windows compile et passe ses tests, mais n'a pas encore tourné sur un vrai PC. Si quelque chose coince, ouvre une *issue* avec le contenu de `%APPDATA%\Claudio\Claudio.log`.

### Option A : le `.exe` tout prêt (le plus simple)

1. Va dans l'onglet **[Releases](https://github.com/sacha9214/claudio/releases/latest)** du dépôt et télécharge `Claudio.exe`. C'est un seul fichier d'environ 80 Mo, sans rien d'autre à installer.
2. Mets-le où tu veux (par exemple `C:\Program Files\Claudio\` ou ton Bureau) et double-clique dessus.
3. **SmartScreen** peut afficher « Windows a protégé votre ordinateur », car l'exe n'est pas signé. Clique sur *Informations complémentaires*, puis sur *Exécuter quand même*. Si Defender bloque le fichier, autorise-le dans *Sécurité Windows › Protection contre les virus et menaces › Historique de protection*.
4. Claudio ne s'ouvre pas en fenêtre : une icône **✦** apparaît dans la zone de notification (en bas à droite, flèche ^) et une petite barre s'affiche en haut de l'écran.
5. Ajoute tes identifiants Claude API (voir [plus bas](#identifiants-claude-api)).
6. Autorise le micro : *Paramètres › Confidentialité et sécurité › Microphone* : active « Autoriser les applications de bureau à accéder au microphone ».
7. Pour la voix en français :
   - *Paramètres › Heure et langue › Langue et région* : ajoute **Français (France)** avec la reconnaissance vocale ;
   - *Paramètres › Confidentialité et sécurité › Voix* : active **Reconnaissance vocale en ligne**.
   - Sans ces réglages, tu peux toujours écrire tes demandes.
8. Appuie sur **Alt+Espace** (ou Ctrl+Alt+Espace si PowerToys l'utilise déjà ; le menu ✦ indique le raccourci retenu) et dis par exemple : « ouvre la calculatrice et calcule 12 fois 7 ».

### Option B : compiler soi-même

1. Installe Git et le SDK .NET 8. Dans PowerShell :
   ```powershell
   winget install Git.Git
   winget install Microsoft.DotNet.SDK.8
   ```
2. Récupère le projet et compile :
   ```powershell
   git clone https://github.com/sacha9214/claudio.git
   cd claudio\windows
   dotnet publish Claudio.Win -c Release -o publish
   ```
3. Lance `publish\Claudio.exe`, puis reprends l'option A à partir de l'étape 3.

Pour vérifier la logique sans toucher à l'écran : `dotnet run --project Claudio.Tests`.

Configuration requise : Windows 11, ou Windows 10 version 2004 ou plus récente, en 64 bits.

## Installation pas à pas (macOS)

Configuration requise : un Mac Apple Silicon (M1 ou plus récent) sous macOS 15 ou plus récent. L'effet verre demande macOS 26.

1. Installe les outils de développement d'Apple :
   ```bash
   xcode-select --install
   ```
2. Récupère le projet, compile et installe l'app dans `/Applications` :
   ```bash
   git clone https://github.com/sacha9214/claudio.git
   ```
   ```bash
   cd claudio/mac && ./build.sh --install
   ```
3. Ajoute tes identifiants Claude API (voir [plus bas](#identifiants-claude-api)).
4. Lance **Claudio** depuis le dossier Applications. Une petite barre apparaît en haut au centre de l'écran.
5. Dans *Réglages Système › Confidentialité et sécurité*, autorise Claudio pour **Accessibilité**, **Enregistrement de l'écran et audio système**, **Micro** et **Reconnaissance vocale**, puis relance-le.
6. Appuie sur **⌥Espace** et parle (ou écris).

Pour que macOS garde les autorisations après chaque recompilation, crée dans *Trousseaux d'accès* un certificat de signature de code nommé **Claudio Local** (*Assistant de certification › Créer un certificat*, type « Signature de code »). `build.sh` l'utilise automatiquement.

## Identifiants Claude API

Claudio utilise **ton propre** compte Claude API. Aucune clé n'est fournie ni écrite dans ce dépôt, et l'usage est facturé sur ton compte, selon les tarifs d'Anthropic (Haiku 5.5, le modèle par défaut, est le moins cher).

**1. Avec la CLI Anthropic (recommandé sur Mac)**

```bash
brew install anthropics/tap/ant
```

```bash
ant auth login
```

Le navigateur s'ouvre, tu te connectes, et Claudio retrouve le jeton tout seul.

**2. Avec une clé API (Windows ou Mac)**

1. Va sur [platform.claude.com](https://platform.claude.com) (la Claude Console), crée un compte, ajoute un moyen de paiement ou des crédits, puis crée une clé dans **API Keys**.
2. Donne-la à Claudio, d'une de ces trois façons :
   - **Windows** : menu ✦ › *Identifiants Claude API…*. Le dossier `%APPDATA%\Claudio` s'ouvre : crée un fichier `api_key` (sans extension) qui contient seulement la clé.
   - **Mac** : crée le fichier `~/.config/claudio/api_key` qui contient seulement la clé.
   - **Variable d'environnement** :
     - Windows (PowerShell) : `setx ANTHROPIC_API_KEY "ta-clé"`, puis relance Claudio.
     - Mac : `export ANTHROPIC_API_KEY=...` dans ton shell.
3. Ne partage jamais ta clé et ne l'ajoute jamais dans un commit. Le `.gitignore` du dépôt exclut les fichiers `api_key`.

Ordre de recherche : `ant`, puis `ANTHROPIC_API_KEY`, puis le fichier `api_key`.

**Confidentialité** : à chaque demande, des captures de ton écran sont envoyées à l'API Claude d'Anthropic. N'utilise pas Claudio sur un écran qui affiche ce que tu ne veux pas envoyer.

## Modes

| Mode | Modèle | Pour quoi |
|---|---|---|
| **Éclair auto** (par défaut) | Haiku 5.5, puis Sonnet 5.5 si besoin | Le meilleur compromis entre vitesse et fiabilité |
| Éclair+ | Sonnet 5.5 | Tâches plus difficiles, un peu plus lent |
| Malin | Sonnet 5.5 avec réflexion | Tâches longues |
| Normal / Rapide | Haiku 5.5 | Outils de computer use classiques |

## Tests

- **Mac** :
  - `Claudio --selftest` vérifie les raccourcis, la voix et les commandes ;
  - `--bench` lance le test de réaction ;
  - `--task "…"` exécute une demande sans la dire.
- **Windows** : `dotnet run --project Claudio.Tests` (et `-- --api-check` pour tester l'API).

## Licence

[MIT](LICENSE). Fais-en ce que tu veux. Les contributions, et surtout les essais sous Windows, sont les bienvenus.

---

## English summary

**Claudio is a voice-driven computer-use assistant built on Claude.** Talk or type, and it looks at your screen, clicks, types, uses shortcuts and menus, then answers in one sentence.

- **macOS**: native Swift app, tested daily.
- **Windows**: C#/.NET 8 port. It builds and passes its tests, but has not yet been run on real Windows hardware. Feedback welcome.
- **Models**: Claude Haiku 5.5, escalating to Sonnet 5.5 when stuck. A simple action takes about 1 s.
- **Safety checks are enforced in code**:
  - no typing into password fields;
  - mandatory confirmation before sending, deleting, buying or publishing;
  - "show me" never clicks.
- **Credentials and privacy**: uses your own Claude API account (`ant auth login` or `ANTHROPIC_API_KEY`). Screenshots are sent to the Anthropic API.
- **Status**: unofficial personal project, not affiliated with Anthropic or OpenAI. MIT licensed.
