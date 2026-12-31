# l09g-uart-root

**RU:** Автоматическое получение root на умной колонке **Xiaomi Mi Smart Speaker (модель L09G, плата AS09A)** через UART. Программа под Windows сама ловит загрузчик U-Boot и загружает штатное ядро так, что первый же процесс — это root-шелл. Пароль не нужен, эксплойтов нет.

**EN:** Automated **root over UART** for the **Xiaomi Mi Smart Speaker (model L09G, board AS09A)**. A Windows program catches the U-Boot bootloader and boots the stock kernel so that the very first process is a root shell. No password, no exploit.

> ⚠️ **RU:** Инструмент для **своего собственного** устройства (право на ремонт/модинг). Нужен физический доступ и пайка. Ничего в стоковой прошивке не перезаписывается — всегда можно вернуть сбросом к заводским/перепрошивкой.
>
> ⚠️ **EN:** This is a **device-owner / right-to-repair** tool. It needs physical access and soldering. It does **not** overwrite the stock system partition — a factory reset / firmware reflash always recovers the device.

---

## Содержимое / Contents

```
l09g-uart-root.exe   Готовая программа (Windows) — ловит U-Boot и даёт root-шелл.
                     Ничего доустанавливать не нужно (работает на любом Win 10/11).
root.ps1             То же самое в виде PowerShell-скрипта (альтернатива / исходник)
src/Program.cs       Исходный код .exe (C#)
autostart.sh         Необязательный хук для постоянного SSH (только по ключу)
images/              Фото подключения
```

---

# 🇷🇺 Русский

## Как это работает

Когда любой компьютер включается, порядок такой: **железо → загрузчик → ядро Linux → первый процесс (init) → и только потом** появляются «пользователи», «логины» и «пароли». Пользователи и права доступа — это надстройка, которую поднимает уже работающая система.

Загрузчик **U-Boot** по своей природе разрешает задать аргументы ядра. Мы дописываем один параметр:

```
rdinit=/sbin/busybox -- sh
```

`rdinit=` говорит ядру: «вместо штатной системы запусти первым процессом обычную командную оболочку». А первый процесс (PID 1) **всегда работает от root (uid 0)**. Поэтому мы сразу оказываемся в root-шелле по тому же проводу UART — без пароля, потому что мы оказались **раньше**, чем вообще родилась система безопасности. Проверять нечего и некого.

Иными словами: **физический доступ к UART = root. Это заложено в конструкцию, а не дырка.** Так работает root почти на любом встраиваемом Linux, где загрузчик не заблокирован secure boot (здесь он не заблокирован — автозагрузка свободно прерывается).

### Почему потом «тяжело» зайти по SSH

SSH — это **сетевая проходная**, и она работает уже **через** систему безопасности. Прежде чем пустить, dropbear ищет пользователя `root` в файле `/etc/passwd`, проверяет разрешённую оболочку по `/etc/shells` и сверяет ключ. А в этой урезанной прошивке (образ Google Cast) корневая ФС — ramfs и она **пустая по части учёток**: нет ни `/etc/passwd`, ни `/etc/group`, ни `/etc/shells`. Поэтому dropbear отвергает вход со словами *«Login attempt for nonexistent user»* — ещё **до** проверки ключа, и снаружи это выглядит обманчиво как `Permission denied (publickey)`.

Файл [`autostart.sh`](autostart.sh) это чинит: создаёт минимальную учётку root (`/etc/passwd`, `/etc/group`, `/etc/shells`) и запускает SSH **только по ключу**.

---

## Что нужно из железа

- 3.3-вольтовый переходник **USB-TTL** (CH340 / CP2102 / FT232 и т.п.).
- Тонкий паяльник, три провода, флюс.
- ПК с Windows 10/11.

---

## Пайка и подключение

На обратной стороне платы **AS09A** есть три контактных пятачка с подписями: **`UART_TX`**, **`UART_GND`**, **`UART_RX`**. Припаиваем к ним три провода.

**Распиновка (перекрёстно!):**

| Переходник USB-TTL | Плата колонки (AS09A) |
|--------------------|-----------------------|
| `TXD`              | `UART_RX`             |
| `RXD`              | `UART_TX`             |
| `GND`              | `UART_GND`            |

> **НЕ** подключайте `5V` и `3V3` — колонка питается от своего блока питания. Общий `GND` обязателен.

![Пайка к плате: UART_TX / UART_GND / UART_RX](images/wiring-board.png)

![Переходник USB-TTL: используем TXD, RXD, GND](images/wiring-adapter.png)

---

## Прошивка / получение root

1. Установите драйвер переходника, если нужно (для CH340 — драйвер CH341SER). В «Диспетчере устройств» появится `COM`-порт.
2. Запустите программу — она сама найдёт порт. **Ничего доустанавливать не нужно**, `.exe` работает на любом Windows 10/11:

   **Вариант А — готовый `.exe` (рекомендуется):** дважды кликните `l09g-uart-root.exe` или запустите в терминале:
   ```
   l09g-uart-root.exe
   l09g-uart-root.exe --port COM10
   ```
   > При первом запуске Windows SmartScreen может предупредить про «неизвестного издателя» (файл без подписи) — нажмите *Подробнее → Выполнить в любом случае*.

   **Вариант Б — PowerShell-скрипт** (то же самое, если предпочитаете исходник):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\root.ps1
   ```

3. Когда программа напишет *«POWER-CYCLE the speaker now»* — **выдерните и снова вставьте питание колонки**. Программа «застучит» в порт, перехватит отсчёт автозагрузки U-Boot и впрыснет root-загрузку.
4. Через несколько секунд в окне появится приглашение `#`. Наберите `id` — должно быть `uid=0(root)`. Готово, вы root.

Чтобы просто открыть серийный терминал (без рутинга):
```
l09g-uart-root.exe --monitor
```
Выход из терминала — **Ctrl+]**.

> Подсказка: перехват проще, если запустить `root.ps1` **до** включения колонки — окно прерывания автозагрузки короткое.

---

## Постоянный SSH (необязательно, только по ключу)

**Проще всего — установщиком в один клик.** `.exe` умеет после рутинга сам развернуть постоянный SSH + OTA-блок на `/data` (dropbear вшит в `.exe`, ты передаёшь только свой публичный ключ):

```
l09g-uart-root.exe --install --pubkey C:\путь\к\твоему_ключу.pub
```

Он поймает U-Boot, загрузится в root, смонтирует `/data`, зальёт dropbear по UART (с проверкой sha256), пропишет `authorized_keys` и `autostart.sh` (SSH на :2222 + [OTA-блок](#блокировка-ota-необязательно)), затем отмонтирует. После перезагрузки:

```
ssh -i C:\путь\к\твоему_ключу -p 2222 root@<IP_колонки>
```

> ⚠️ Серийная заливка dropbear идёт по UART (~30 c). В стоковую прошивку ничего не пишется — всё только в `/data`. Публичный ключ создаётся так: `ssh-keygen -t ed25519 -f my_key` → используешь `my_key.pub`.

### Вручную (если хочешь контролировать процесс)

Root через UART пропадает после перезагрузки. Чтобы иметь постоянный доступ по сети — положите на раздел `/data`:

- свой **публичный** ключ в `/data/ssh/authorized_keys`;
- статический aarch64-бинарник **dropbear** в `/data/uartroot/bin/dropbear` (+ симлинки `dropbearkey`);
- хук [`autostart.sh`](autostart.sh) в `/data/autostart.sh` (прошивка выполняет его при каждой загрузке).

После этого колонка поднимает SSH на порту **2222**, вход — **только по ключу** (пароли и telnet выключены). Приватный ключ остаётся у вас. **Никаких своих ключей и бинарников в этом репозитории нет — приносите свои.**

```
ssh -i <ваш_приватный_ключ> -p 2222 root@<IP_колонки>
```

---

## Блокировка OTA (необязательно)

Стоковая прошивка сама обновляется «по воздуху» (OTA), а обновление **затирает root**. Хук [`autostart.sh`](autostart.sh) умеет это блокировать — переключатель `BLOCK_OTA=1` в начале файла (`0` — выключить). Блокировка **обратимая** и **не ломает Cast** (`cast_receiver` не трогается):

- **`update_engine`** (апдейтер Cast/Omaha) ходит на `tools.google.com` — этот хост прописывается в `/etc/hosts` на `127.0.0.1`. `localhost` сохраняется, весь `google.com` НЕ блокируется.
- **`ota_service`** (`mi_ota_service`, Xiaomi-OTA) — `stop` + `kill`.
- Удаляется уже скачанный образ `/data/chrome/cache/ota.zip`.

Применяется при каждой загрузке (том `/etc` волатильный, сбрасывается на каждом старте).

---

## Безопасность и восстановление

- Доступ получается **локально, по проводу**, без эксплойтов и без сети.
- SSH (если включите) — **только по ключу**, нестандартный порт, никаких бэкдоров.
- Стоковый системный раздел (`/system.ro`) только для чтения и не трогается; все изменения живут в пользовательском `/data`.
- Сброс к заводским / перепрошивка полностью всё убирают.

---

# 🇬🇧 English

## How it works (in plain language)

When any computer boots, the order is: **hardware → bootloader → Linux kernel → the first process (init) → and only then** do "users", "logins" and "passwords" appear. Users and permissions are a layer the already-running system brings up.

The **U-Boot** bootloader, by design, lets you set kernel arguments. We add one:

```
rdinit=/sbin/busybox -- sh
```

`rdinit=` tells the kernel: "instead of the normal system, run a plain shell as the first process." And the first process (PID 1) **always runs as root (uid 0)**. So you land straight in a root shell over the same UART wire — no password, because you arrived **before** the security system was even born. There is nothing and no one to check.

In other words: **physical UART access = root. That is by design, not a bug.** This is how root works on almost any embedded Linux where the bootloader is not locked by secure boot (here it is not — autoboot is freely interruptible).

### Why SSH is the *hard* part afterwards

SSH is a **network gate** that works **through** the security system. Before letting you in, dropbear looks up user `root` in `/etc/passwd`, checks the allowed shell in `/etc/shells`, and verifies your key. But in this stripped firmware (a Google Cast image) the root filesystem is a ramfs that is **empty of account data**: there is no `/etc/passwd`, `/etc/group` or `/etc/shells`. So dropbear rejects the login with *"Login attempt for nonexistent user"* — **before** it ever checks the key, which misleadingly looks like `Permission denied (publickey)` from the outside.

[`autostart.sh`](autostart.sh) fixes this: it creates a minimal root account (`/etc/passwd`, `/etc/group`, `/etc/shells`) and starts **key-only** SSH.

---

## Hardware you need

- A 3.3V **USB-TTL** adapter (CH340 / CP2102 / FT232 ...).
- A fine soldering iron, three wires, flux.
- A Windows 10/11 PC.

---

## Soldering & wiring

The back of the **AS09A** board has three labeled pads: **`UART_TX`**, **`UART_GND`**, **`UART_RX`**. Solder three wires to them.

**Pinout (cross-connected!):**

| USB-TTL adapter | Speaker board (AS09A) |
|-----------------|-----------------------|
| `TXD`           | `UART_RX`             |
| `RXD`           | `UART_TX`             |
| `GND`           | `UART_GND`            |

> Do **NOT** connect `5V` or `3V3` — the speaker is powered by its own PSU. A common `GND` is required.

![Soldered to the board: UART_TX / UART_GND / UART_RX](images/wiring-board.png)

![USB-TTL adapter: use TXD, RXD, GND](images/wiring-adapter.png)

---

## Flashing / getting root

1. Install the adapter driver if needed (CH340 → CH341SER). A `COM` port will appear in Device Manager.
2. Run the program — it auto-detects the port. **Nothing to install**; the `.exe` runs on any Windows 10/11:

   **Option A — the ready-made `.exe` (recommended):** double-click `l09g-uart-root.exe`, or run it in a terminal:
   ```
   l09g-uart-root.exe
   l09g-uart-root.exe --port COM10
   ```
   > On first launch Windows SmartScreen may warn about an "unknown publisher" (the file is unsigned) — click *More info → Run anyway*.

   **Option B — the PowerShell script** (same thing, if you prefer the source):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\root.ps1
   ```

3. When it says *"POWER-CYCLE the speaker now"* — **unplug and replug the speaker's power**. The program hammers the port, interrupts the U-Boot autoboot countdown and injects the root boot.
4. After a few seconds you get a `#` prompt. Type `id` — it should show `uid=0(root)`. You are root.

Just a serial terminal (no rooting):
```
l09g-uart-root.exe --monitor
```
Leave the terminal with **Ctrl+]**.

### Build the .exe from source (optional)

The `.exe` is built with the C# compiler that ships with every Windows 10/11
(no SDK, no install needed):

```
csc /optimize+ /out:l09g-uart-root.exe /r:System.Management.dll src\Program.cs
```
(`csc.exe` lives in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\`.)
It depends only on .NET Framework 4.x, which is built into Windows.

> Tip: catching is easier if you start `root.ps1` **before** powering the speaker on — the interrupt window is short.

---

## Persistent SSH (optional, key-only)

**Easiest — the one-click installer.** The `.exe` can set everything up after rooting: it deploys persistent SSH + the OTA block onto `/data` (dropbear is bundled inside the `.exe`; you only pass your own public key):

```
l09g-uart-root.exe --install --pubkey C:\path\to\your_key.pub
```

It catches U-Boot, boots to root, mounts `/data`, transfers dropbear over UART (sha256-verified), writes `authorized_keys` and `autostart.sh` (SSH on :2222 + the [OTA block](#blocking-ota-optional)), then unmounts. After a reboot:

```
ssh -i C:\path\to\your_key -p 2222 root@<speaker_ip>
```

> ⚠️ The dropbear transfer goes over UART (~30 s). Nothing is written to the stock firmware — everything lives in `/data`. Make a key with `ssh-keygen -t ed25519 -f my_key`, then use `my_key.pub`.

### Manual (if you want to drive it yourself)

UART root is gone after a reboot. For persistent network access, place on the `/data` partition:

- your **public** key in `/data/ssh/authorized_keys`;
- a static aarch64 **dropbear** binary in `/data/uartroot/bin/dropbear` (+ `dropbearkey` symlink);
- the [`autostart.sh`](autostart.sh) hook as `/data/autostart.sh` (the firmware runs it on every boot).

The speaker then serves SSH on port **2222**, **key-only** (passwords and telnet disabled). Your private key stays with you. **This repo ships no keys and no binaries — bring your own.**

```
ssh -i <your_private_key> -p 2222 root@<speaker_ip>
```

---

## Blocking OTA (optional)

The stock firmware updates itself over the air (OTA), and an update **wipes root**. The [`autostart.sh`](autostart.sh) hook can block this — toggle `BLOCK_OTA=1` at the top of the file (`0` disables it). The block is **reversible** and does **not** break Cast (`cast_receiver` is left alone):

- **`update_engine`** (the Cast/Omaha updater) talks to `tools.google.com` — that host is pinned to `127.0.0.1` in `/etc/hosts`. `localhost` is kept; `google.com` as a whole is NOT blocked.
- **`ota_service`** (`mi_ota_service`, Xiaomi OTA) — `stop` + `kill`.
- Any already-downloaded `/data/chrome/cache/ota.zip` image is removed.

Re-applied on every boot (the `/etc` filesystem is volatile and reset at each start).

---

## Safety & recovery

- Access is obtained **locally, over a wire**, with no exploit and no network.
- SSH (if you enable it) is **key-only**, on a non-standard port, with no backdoors.
- The stock system partition (`/system.ro`) is read-only and untouched; all changes live in user `/data`.
- A factory reset / firmware reflash removes everything.

---

## License

MIT — see [LICENSE](LICENSE). Provided as-is, without warranty. You are responsible for your own hardware.
