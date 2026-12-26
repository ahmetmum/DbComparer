# DbComparer

Bir uygulamanın dev / test / qa / prod veritabanlarını bir workspace'te toplar; şema ve veri farklarını gösterir, seçtiklerini istediğin yönde aktarır. PostgreSQL 12+ ve SQL Server 2016 SP1+ / Azure SQL. Windows, macOS, Linux (.NET 11 + Avalonia).

```powershell
dotnet run --project src/DbComparer.App
```

## Nasıl çalışır
- **Workspace** (`.dbcmp`): ortamlar ve tablo ayarları. Paylaşılabilir; parola içermez. Parolalar oturumda tutulur, istenirse Windows'ta DPAPI ile `%APPDATA%\DbComparer` altında saklanır.
- **Ortam özeti**: tüm ortamların kaynağa göre durumu tek tabloda.
- **Şema**: tablo, kolon, kısıt, index, view, fonksiyon, prosedür, trigger, sequence, tip, rol ve yetkiler. Silmeler, roller ve yetkiler seçili gelmez.
- **Veri**: seçilen tablolar anahtar sırasıyla akıtılarak karşılaştırılır. Anahtar, yok sayılan kolon ve WHERE tablo başına ayarlanır.
- **EF migration**: `__EFMigrationsHistory` tablolarını ve (seçilirse) koddaki migration'ları karşılaştırır. Salt okunur, projeyi derlemez.
- **Elle yapılmış değişiklikler**: her ortam için, ona uygulanmış migration'lardan geçici bir veritabanı (`dbcomparer_shadow_…`) kurup ortamla karşılaştırır. `dotnet ef` aracı gerekir; EF projesini derler ve tasarım zamanı kodunu çalıştırır. Geçici veritabanı seçtiğin prod olmayan sunucuda açılır (CREATE DATABASE yetkisi gerekir) ve iş bitince silinir. Roller ve yetkiler denetlenmez.
- **Bekleyen migration'ları uygulama**: EF'in ürettiği SQL'i önizleme ve onaydan sonra seçili hedefe tek transaction'da uygular; geçmiş tablosu EF'in kendi ifadeleriyle güncellenir. Uygulamadan önce `Down` adımlarından geri alma dosyası kaydedilir. Transaction içinde çalışamayan migration'lar (ör. `CREATE INDEX CONCURRENTLY`) hata verip geri alınır; onları `dotnet ef` ile uygula.

## Güvenlik
- Aktarım tek transaction'dır; hata olursa tümü geri alınır. İstisna: PostgreSQL'de enum'a eklenen değerler önce ayrı kaydedilir.
- Prod işaretli hedefe yazmak için ortam adını elle yazmak gerekir.
- Geri alma dosyaları `%APPDATA%\DbComparer\backups` altındadır. Veri dosyası **gerçek satırları içerir**. Şema dosyası yapıyı geri getirir, silinen veriyi getirmez.

## Otomatik aktarılmayanlar
Gösterilir ama elle yapılmalıdır: SQL Server'da identity ekleme/kaldırma, temporal / bellek içi / bölümlenmiş tablolar; PostgreSQL'de enum'dan değer silme, domain/composite tip değişikliği, bölümleme değişikliği.
Uyarı olarak listelenir: RLS politikaları, aggregate'ler, CLR/şifreli modüller, XML/spatial index'ler.
Karşılaştırılmaz: açıklamalar (comment / extended property), nesne sahipliği, synonym. Yeniden adlandırma "ekle + sil" görünür.

## Testler
```powershell
tests\run-tests.ps1                                  # motorlar
tests\run-tests.ps1 -Project DbComparer.UiTests      # arayüz, görünmez pencerede
```
Geçici bir PostgreSQL kümesi ve LocalDB örneği açıp siler; var olan veritabanlarına dokunmaz.
