# Optimisation du client (bgfx / SDL3 / x64)

Suivi des optimisations de rendu et de fluidité du TClient.

**Cible :**
- Windows uniquement, jusqu'à Windows 7.
- 2 à 3 Go de RAM et de vieux GPU.

**Règles :**
- On optimise d'abord en monothread. Le multithreading vient tout à la fin.
- On garde l'overlay de debug bgfx.
- On mesure chaque étape avec l'overlay et les outils décrits plus bas.

## Résultats

Mesures faites dans une ville chargée, en 1280x960, sur une RTX 3070.

| Étape | FPS |
|---|---|
| Départ | ~80 |
| Accélération du renderer bgfx (`2e13bc4`) | ~200 |
| ViewRange 2.5 + TextureDetail 2 (vue lointaine) | 90–105 |
| FPS regagnés à longue portée (PR #9, `735d671`) | ~158–210 |

## Ce qui est fait

### Renderer bgfx (`2e13bc4`)
- **Uniforms du vertex shader :** la palette `u_tWorld[768]` ne sert plus qu'aux draws skinnés (POS_B4). Les autres envoient un cbuffer de 1,5 Ko au lieu de 13,8 Ko par draw.
- **Uniforms recalculés seulement quand les états changent :** caméra, lumières, palette.
- **Pixel shader rapide :** `ffp_fs_fast.sc` gère le cas stage 0 seul, soit environ 98 % des draws.
- **Buffers dynamiques mis à jour sur place :** un `DynamicVertexBuffer` par layout, avec une plage modifiée. On ne recopie dans un buffer transient que si le buffer a déjà été dessiné puis modifié dans la même frame. Le transient passe de 20 Mo à 0,8 Mo.
- **Animations :** recherche binaire des clés et sommes de positions cumulées. `D3DXMatrixTransformation` est calculé en forme fermée.
- **Textures :** `BGFX_CONFIG_MAX_TEXTURES` passe à 16384 et les textures en échec sont ignorées.

### Distance de vue (PR #9)
- **Réglage :** clé `ViewRange` (1 à 2.5) dans `config.ini`, branchée sur le slider de portée en jeu. Le slider va de la portée minimale à 2.5.
- **Ce qui est repoussé :** le brouillard, plafonné à 240 unités (fenêtre de terrain 3x3), les distances de culling, le LOD des meshes et le `LODBound` du terrain.
- **Fenêtre d'objets :** elle va jusqu'à 61×61 cases. Les cases extérieures ne contiennent que des meshes. Les PNJ, effets, sons et collisions restent dans l'anneau intérieur de 19×19.

### FPS regagnés à longue portée (PR #9)
- **Caches :** slots de texture dans `renderer_d3d11.cpp`, os et actions dans `TachyonObject` (`ReuseBones`).
- **Texte multi-ligne :** les polices sont gardées en cache au lieu d'être re-rasterisées par GDI+ à chaque frame (`TComponent`).
- **Objets visibles :** une seule passe `ResetVisibleOBJ` par frame au lieu de deux.

### Marques au sol sous bgfx (PR #9)
- **`D3DRS_DEPTHBIAS` ×16** (`DEPTHBIAS_SCALE` dans `TRenderBGFX.cpp`). Supprime les lignes de grille sous l'anneau de cible.
- **`MIPFILTER = NONE` émulé par un biais de LOD de −16.** Les samplers bgfx utilisent toujours les mips, ce qui créait des traînées hors de l'anneau.
- **`RenderTSQUARE` dessiné en une seule liste de triangles**, avec une hauteur calculée une fois par point de grille.

### Saccade à la rotation (PR #9)
- **Cause :** l'index buffer du terrain ne garde que les blocs dans le secteur de vue. Il est reconstruit à chaque rotation de plus de 30° (`CTClientMAP::ResetVB`), ce qui coûte 25 à 40 ms en ViewRange 2.5.
- **Cache des copies de textures du terrain** (`m_dwUnitGEN`, `m_vTexKEY`) : on ne recopie que quand les cellules chargées changent.
- **Buffers statiques réutilisés dans `ResetVB32` :** plus d'allocations à chaque reconstruction.
- **Résultat :** les pics passent de 45–77 ms à 23–35 ms.

### Fluidité (après PR #9)
- **Horloge précise :** `CTClientApp::GetPreciseTick()` utilise `QueryPerformanceCounter`, précis à la ms, au lieu de `GetTickCount`, qui avance par pas d'environ 16 ms. Au-delà de 60 FPS, le temps du jeu restait figé 2 ou 3 frames puis sautait.
- **Noms et icônes qui tremblaient au-dessus des têtes :** la police est échantillonnée en POINT, et la position projetée avait des fractions de pixel qui changeaient à chaque frame. Le coin du nom est maintenant arrondi au pixel entier (`CTClientGame::RenderTTEXT`).

## Essayé puis rejeté

- **Reconstruction du terrain étalée sur plusieurs frames ("option A") :** la rotation est fluide, mais le terrain affiché est en retard. On voit des bâtiments derrière les montagnes, même avec une marge de ±45°. Ne pas reproposer.
- **Refonte du lissage des polices :** annulée à la demande de l'utilisateur.

## Reste à faire

### Fluidité
1. **Refaire une mesure de la rotation** sans autre jeu lancé. La dernière mesure était faussée.
2. **Accélérer `GetVBIndex32`**, environ 30 % du coût de reconstruction du terrain.
3. **Textures et buffers libérés puis recréés** quand des objets entrent ou sortent de la vue : 1 à 5 par frame en tournant. On pourrait les garder en cache.

### Beauté et portée
4. **Terrain 5x5 (P4)** pour lever le plafond de brouillard à 240 unités. Surveiller la RAM, la cible étant 2–3 Go.
5. **Regroupement des draws lointains (P5).**
6. **Clé de config pour l'anisotrope**, aujourd'hui forcé à 16x (`m_bAniso` toujours TRUE), pour les vieux GPU.

### Défauts visuels
7. **Bulle de discussion :** même arrondi au pixel que les noms.
8. **Texte multi-ligne :** rendu à confirmer visuellement.

### CPU et GPU, gains plus petits
9. **`GetWaterHeight`** parcourt tous les triangles pour chaque objet en mouvement.
10. **Un seul pixel shader géant avec `discard`,** ce qui casse l'early-Z.
11. **Vue 8 :** 6,8 ms de GPU pour 362 draws, toujours inexpliqué.

### Tout à la fin
12. **Multithreading :** construire le terrain dans un thread séparé et activer `BGFX_CONFIG_MULTITHREADED` (`Client/CMakeLists.txt`).

## Outils de mesure

Les fichiers drapeaux sont dans `%TEMP%`. Le client les lit une fois par seconde, et **seulement pendant le rendu en jeu**. Il faut les créer une fois en jeu, car l'écran de login les consomme.

| Drapeau | Sortie | Contenu |
|---|---|---|
| `tclient-prof.flag` (contient la durée en s, ex. `10`) | `tclient-prof.txt` | Profileur par échantillonnage (`TSampler.h`) |
| `tclient-bgfx-bench.flag` | `tclient-bgfx-bench.txt` | Un bloc par seconde : FPS, frame max, temps CPU par étape, compteurs, uploads de textures, buffers créés, nombre de textures |
| `tclient-bgfx-dump.flag` | dump des draws | États de rendu de chaque draw |

Pour instrumenter le code, `TPerfLap.h` fournit :
- `TPERF_LAP("nom")` : temps d'une étape ;
- `TPERF_ZONE("*nom")` : zone chronométrée ;
- `TPERF_COUNT("nom", n)` : compteur.

Exemple : la zone `*terrain vb` mesure la reconstruction du terrain.

## Notes sur l'émulation D3D9 → bgfx
- Presque tous les draws font un alpha-test (> 0) et un alpha-blend.
- `D3DRS_DEPTHBIAS` a besoin d'une marge dans le shader (`DEPTHBIAS_SCALE`).
- `MIPFILTER = NONE` doit lire uniquement le niveau 0.
- Le filtre de minification est forcé en ANISOTROPIC 16x.
- Le client est limité par le CPU sur une RTX 3070 : le GPU est souvent inactif.
