# Charlie Murder para PS Vita

Versión de Charlie Murder para PS Vita a 30 fps estables, sin overclock. El kit **no trae el juego**: crea el vpk en tu
PC a partir de **tu propia copia de Steam**. Nada del juego se descarga ni se comparte.

## Qué necesitas

- Charlie Murder comprado en Steam e instalado en tu PC (ábrelo una vez desde Steam para que aparezcan los nombres de
  los logros).
- Windows 10 u 11 con **WSL y Ubuntu**. Si no lo tienes, abre PowerShell como administrador, ejecuta `wsl --install` y
  reinicia.
- **.NET 8 Runtime** (gratis, de Microsoft): https://dotnet.microsoft.com/download/dotnet/8.0
- Unos 6 GB libres durante la instalación, y conexión a internet la primera vez. El instalador descarga VitaSDK desde
  github.com/vitasdk (te pregunta antes) y los iconos de los logros desde Steam.
- Una PS Vita con HENkaku/Ensō, VitaShell y el archivo `ur0:data/libshacccg.suprx`. Ese archivo lo extrae en la propia
  Vita la app **ShaRKF00D**.

## Instalación

1. Descomprime el kit en una carpeta.
2. Ejecuta `instalar.bat`. Busca el juego solo. Si no lo encuentra, ejecútalo así:
   `instalar.bat -Steam "D:\SteamLibrary\steamapps\common\Charlie Murder"`.
   Tarda entre 10 y 30 minutos según el PC (7 minutos en el de pruebas), más la descarga de VitaSDK la primera vez.
3. Al terminar, la carpeta `salida` contiene:
   - `CharlieMurder.vpk`: cópialo a la Vita e instálalo con VitaShell.
   - `ux0\`: copia su carpeta `data` a la raíz de `ux0:` (son unos 790 MB con el sonido y los datos del juego).
4. Abre **Charlie Murder** en la Vita.

## Cosas útiles

- Las partidas se guardan en `ux0:data/cmrebuild/save`. Los logros se guardan en `ux0:data/cmrebuild/achievements.txt`
  y se ven en el menú de logros del juego.
- En Opciones, la fila **TRIGGERS** elige si los gatillos L2/R2 van en el panel táctil frontal o en el trasero.
- No hay juego en línea ni logros de Steam.

## Licencia y créditos

Nuestro código es MIT (`LICENSE`). FNA sigue siendo Ms-PL. Las demás piezas y los créditos están en `THIRD_PARTY.md`.
Charlie Murder es © Ska Studios. Este proyecto no está afiliado a Ska Studios.
