# no-censor

A small Windows screenshot tool in the spirit of quick "select an area and share" tools, built for one job: **hiding things before you share a screenshot.** Pick an area, then cover as many parts of it as you like with a **black redaction bar**, a **blur** or **pixelation**, and copy or save the result.

[Türkçe aşağıda](#türkçe)

![Overlay with two black bars, a blurred block and a pixelated avatar](docs/overlay.png)

Result copied to the clipboard:

![Exported crop](docs/result.png)

## Features

- **PrintScreen** (or **Ctrl+Shift+X**) freezes the screen and opens the overlay; works across multiple monitors.
- Drag to pick an area; move it or resize it with the 8 handles.
- **Any number** of redactions inside the area, mixed freely:
  - **Redact** – solid black bar (the safe choice: nothing can be recovered)
  - **Blur** – heavy blur
  - **Pixelate** – mosaic blocks
- Right-click a covered part to remove it; undo / redo.
- **Copy** to the clipboard (Enter / Ctrl+C) or **Save** as PNG / JPG (Ctrl+S).
- Lives in the tray, optional "Start with Windows". No network, no settings files, no telemetry.

## Shortcuts

| Key | Action |
| --- | --- |
| PrintScreen / Ctrl+Shift+X | Start a capture |
| Drag | Pick the area (then draw covers inside it) |
| A / R / B / P | Area · Redact · Blur · Pixelate tool |
| Right-click on a cover | Remove it |
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Delete | Remove the last cover |
| Ctrl+A | Select the whole screen |
| Enter / Ctrl+C | Copy and close |
| Ctrl+S | Save as PNG / JPG |
| Esc | Cancel |

If PrintScreen is already used by Windows ("Use the Print screen key to open screen capture" in *Settings → Accessibility → Keyboard*), turn that off, or use Ctrl+Shift+X. Running `no-censor.exe` again while it is in the tray also starts a capture, so you can pin it to the taskbar or bind it to a mouse button.

## Install

Download `no-censor.exe` from [Releases](../../releases) and run it. It needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (Windows will offer to install it if missing).

### Build from source

```powershell
git clone https://github.com/blgymtr/no-censor
cd no-censor/src
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ../dist
```

Smoke test without touching the real screen (draws a fake screen, drives the overlay with simulated mouse drags, writes `ui.png`, `result.png` and `check.txt`):

```powershell
../dist/no-censor.exe --demo ./demo-out
```

## A note on blur

Blur and pixelation are fine for casual hiding, but for passwords, card numbers or anything that really matters use **Redact**. A black bar replaces the pixels completely; blurred text of a known font can sometimes be guessed.

## License

MIT

---

## Türkçe

Paylaşmadan önce ekran görüntüsünde bir şeyleri gizlemek için yapılmış küçük bir Windows ekran alıntısı aracı. Bir alan seç, içinde istediğin kadar yeri **siyah bantla**, **bulanıklaştırarak** ya da **pikselleştirerek** kapat, sonucu kopyala ya da kaydet.

### Özellikler

- **PrintScreen** (ya da **Ctrl+Shift+X**) ekranı dondurur ve seçim ekranını açar; birden çok monitörde çalışır.
- Sürükleyerek alan seç; alanı taşı ya da 8 tutamaçla boyutlandır.
- Alanın içinde **sınırsız sayıda** kapatma, istediğin gibi karışık:
  - **Redact** – düz siyah bant (en güvenlisi: altındaki geri getirilemez)
  - **Blur** – güçlü bulanıklık
  - **Pixelate** – mozaik bloklar
- Kapatılmış bir yere sağ tıklayınca silinir; geri al / yinele var.
- **Copy** ile panoya (Enter / Ctrl+C) ya da **Save** ile PNG / JPG olarak kaydet (Ctrl+S).
- Sistem tepsisinde durur, isteğe bağlı "Windows ile başlat". İnternete bağlanmaz, ayar dosyası ve telemetri yok.

### Kısayollar

| Tuş | İş |
| --- | --- |
| PrintScreen / Ctrl+Shift+X | Alıntı başlat |
| Sürükle | Alanı seç (sonra içinde kapatma çiz) |
| A / R / B / P | Alan · Siyah bant · Bulanık · Piksel aracı |
| Kapatmaya sağ tık | Sil |
| Ctrl+Z / Ctrl+Y | Geri al / yinele |
| Delete | Son kapatmayı sil |
| Ctrl+A | Tüm ekranı seç |
| Enter / Ctrl+C | Kopyala ve kapat |
| Ctrl+S | PNG / JPG kaydet |
| Esc | Vazgeç |

PrintScreen tuşunu Windows kullanıyorsa (*Ayarlar → Erişilebilirlik → Klavye* altındaki "Ekran alıntısı açmak için Print Screen tuşunu kullan"), onu kapat ya da Ctrl+Shift+X kullan. Uygulama tepsideyken `no-censor.exe`'yi yeniden çalıştırmak da alıntı başlatır.

### Kurulum

[Releases](../../releases) sayfasından `no-censor.exe`'yi indirip çalıştır. [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) gerekir (yoksa Windows kurmayı önerir). Kaynaktan derleme komutları yukarıda.

### Bulanıklık hakkında

Bulanıklık ve piksel sıradan gizleme için yeterli; şifre, kart numarası gibi gerçekten önemli şeyler için **Redact** (siyah bant) kullan. Siyah bant pikselleri tamamen değiştirir; bulanık metin bazen tahmin edilebilir.
