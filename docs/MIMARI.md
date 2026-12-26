# Teknik mimari

.NET 11, Avalonia 12 ve MVVM. Sunucu bileşeni yoktur: uygulama veritabanlarına doğrudan bağlanır, telemetri göndermez.

## Topoloji
```mermaid
flowchart LR
  subgraph pc["Kullanıcının bilgisayarı"]
    app["DbComparer"]
    ws[(".dbcmp workspace<br/>parolasız")]
    home[("%APPDATA%\DbComparer<br/>şifreli parolalar, geri alma dosyaları")]
    ef["dotnet ef<br/>(isteğe bağlı)"]
    src["EF Core projesi"]
    app --- ws
    app --- home
    app --> ef --> src
  end
  subgraph alt["Prod dışı sunucular"]
    dev[(Dev)]
    test[(Test)]
    qa[(QA)]
    tmp[("dbcomparer_shadow_…<br/>geçici")]
  end
  prod[(Prod)]
  app -->|"5432 / 1433"| dev & test & qa
  app -->|"kur, oku, sil"| tmp
  app -->|"oku; yazma adla onaylanır"| prod
```
Bilgisayardan her veritabanına ağ erişimi gerekir (varsayılan PostgreSQL 5432, SQL Server 1433). Ortamlar birbirine bağlanmaz; veri uygulamanın üzerinden geçer.

## Bileşenler
```mermaid
flowchart TB
  subgraph App["DbComparer.App"]
    v["Views"] --> vm["ViewModels"]
  end
  subgraph Core["DbComparer.Core"]
    w["Workspaces<br/>dosya, parola"]
    c["Connections<br/>Npgsql, SqlClient"]
    s["Schema<br/>katalog okuma, karşılaştırma"]
    d["Data<br/>akış halinde karşılaştırma"]
    e["Ef<br/>migration durumu, sapma, uygulama"]
    dep["Deploy<br/>script üretme, çalıştırma"]
  end
  vm --> w & s & d & e & dep
  s & d & e & dep --> c
  e --> s
```

| Klasör | Sorumluluk |
|---|---|
| `Schema` | `PgSchemaReader` ve `MsSchemaReader` katalogları ortak modele okur; `SchemaComparer` tek tek seçilebilir değişiklikler üretir |
| `Data` | Satırları anahtar sırasıyla akıtıp birleştirir; tüm tabloyu belleğe almaz |
| `Deploy` | Değişiklikleri bağımlılık sırasına dizer, tek transaction'da çalıştırır |
| `Ef` | Geçmiş tablosunu okur, `dotnet ef` ile SQL ürettirir, geçici veritabanıyla sapma bulur |
| `Workspaces` | `.dbcmp` dosyası, parola deposu, geri alma klasörü |

## Aktarım akışı
```mermaid
sequenceDiagram
  actor K as Kullanıcı
  participant A as DbComparer
  participant S as Kaynak
  participant H as Hedef
  K->>A: Karşılaştır
  par
    A->>S: Oku
  and
    A->>H: Oku
  end
  A-->>K: Farklar
  K->>A: Seç ve önizle
  A-->>K: SQL ve uyarılar
  K->>A: Uygula (prod: ortam adını yaz)
  A->>A: Geri alma dosyasını kaydet
  A->>H: BEGIN … değişiklikler
  alt Hata ya da beklenmeyen satır sayısı
    A->>H: ROLLBACK
  else Başarılı
    A->>H: COMMIT
  end
```

## Elle değişiklik denetimi
```mermaid
flowchart LR
  h["Ortamın migration geçmişi"] --> l["Uygulanmış migration'lar"]
  p["EF projesi"] --> l
  l --> t["Geçici veritabanını kur"] --> k["Şema karşılaştır"]
  o["Ortamın gerçek şeması"] --> k
  k --> r["Migration'larla açıklanamayan farklar"]
  k --> x["Geçici veritabanını sil"]
```
Bekleyen ve atlanmış migration'lar geçici veritabanına girmez; bu yüzden elle değişiklik gibi görünmezler.

## Tasarım kararları
- **Çeviri:** koddaki Türkçe metin aynı zamanda anahtardır (`L.T`, `L.F`, XAML'de `v:T`); İngilizcesi `en.json` dosyasındadır. Eksik çeviriyi testler yakalar.
- **Şema motoru projenin içinde:** DacFx gibi bir bağımlılık yok; iki motor aynı modeli ve aynı arayüzü kullanır.
- **Değerler kayıpsız metin olarak taşınır:** tarih, ondalık ve ikili veriler sürücü dönüşümünden etkilenmez.
- **Satırlar beklenen eski değerle eşleştirilir:** hedef önizlemeden sonra değiştiyse satır sayısı tutmaz ve işlem geri alınır.
- **`dotnet ef` çağrıları sıralıdır:** araç, projenin `obj` klasörüne yazdığı için aynı anda iki çağrı çakışır.

## Güvenlik
- Parolalar workspace dosyasına yazılmaz. "Hatırla" seçilirse Windows DPAPI ile, o Windows hesabına özel şifrelenir.
- Prod işareti workspace'tedir ve uygulama tarafında bir önlemdir; gerçek sınırı veritabanı yetkileri koymalıdır.
- EF özellikleri kullanıcının projesini derleyip çalıştırır; yalnızca güvendiğin projeyi seç.

## Yeni veritabanı eklemek
`DbEngine` değeri, bağlantı (`DbConnector`), katalog okuyucu, `SqlDialect`, `SchemaScriptBuilder` ve `Data` içindeki motora özgü SQL ile `tests/` altında bir hedef gerekir.
