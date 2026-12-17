using System.Globalization;

namespace Lupa.Core;

/// <summary>English or Turkish, picked from the Windows display language.</summary>
public static class Loc
{
    public static bool IsTurkish { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr";

    public static string T(string en, string tr) => IsTurkish ? tr : en;

    public static string KindName(CrashKind k) => k switch
    {
        CrashKind.BlueScreen => T("Blue screen", "Mavi ekran"),
        CrashKind.PowerButton => T("Forced power-off", "Güç tuşuyla kapatma"),
        CrashKind.SuddenReset => T("Sudden reset", "Ani kapanma"),
        CrashKind.HardwareError => T("Hardware error", "Donanım hatası"),
        CrashKind.GpuReset => T("Graphics reset", "Ekran kartı sıfırlandı"),
        CrashKind.DiskError => T("Disk error", "Disk hatası"),
        CrashKind.AppCrash => T("App crashed", "Uygulama çöktü"),
        CrashKind.AppHang => T("App stopped responding", "Uygulama yanıt vermedi"),
        CrashKind.ServiceCrash => T("Service stopped", "Hizmet durdu"),
        CrashKind.ShutdownCut => T("Cut off while shutting down", "Kapanırken kesildi"),
        _ => k.ToString(),
    };

    public static string KindMeaning(CrashKind k) => k switch
    {
        CrashKind.PowerButton => T("The power button was held until the PC turned off — usually after a freeze.",
                                   "Güç tuşuna bilgisayar kapanana kadar basılı tutuldu — genelde bir donmadan sonra."),
        CrashKind.SuddenReset => T("The PC turned off or restarted without a blue screen: a hard freeze, a power cut, the power supply (PSU), or the reset button.",
                                   "Bilgisayar mavi ekran olmadan kapandı ya da yeniden başladı: tam donma, elektrik kesintisi, güç kaynağı (PSU) ya da yeniden başlatma tuşu."),
        CrashKind.HardwareError => T("The CPU, memory or a PCIe device reported an error to Windows. A corrected error did not stop the PC; a fatal one did.",
                                     "İşlemci, bellek ya da bir PCIe cihazı Windows'a hata bildirdi. Düzeltilen hata bilgisayarı durdurmadı; ölümcül olan durdurdu."),
        CrashKind.GpuReset => T("The graphics driver stopped responding; Windows reset it and the PC kept running (the screen may have gone black for a moment).",
                                "Ekran kartı sürücüsü yanıt vermeyi kesti; Windows onu sıfırladı ve bilgisayar çalışmaya devam etti (ekran bir an kararmış olabilir)."),
        CrashKind.DiskError => T("A disk could not read or write some data, or Windows found damage on it.",
                                 "Bir disk bazı verileri okuyamadı ya da yazamadı, ya da Windows diskte hasar buldu."),
        CrashKind.AppCrash => T("The app hit an error it could not handle and Windows closed it. The rest of the PC kept running.",
                                "Uygulama başa çıkamadığı bir hataya düştü ve Windows onu kapattı. Bilgisayarın geri kalanı çalışmaya devam etti."),
        CrashKind.ShutdownCut => T("Windows was shutting down when the power went: the shutdown hung, or the power was cut before it finished. The PC was not in use; this is not a crash.",
                                   "Windows kapanırken elektrik gitti: ya kapanma takıldı ya da bitmeden güç kesildi. Bilgisayar kullanımda değildi; bu bir çökme değil."),
        CrashKind.AppHang => T("The app stopped responding and was closed, by you or by Windows.",
                               "Uygulama yanıt vermeyi kesti ve kapatıldı; ya sen kapattın ya da Windows."),
        CrashKind.ServiceCrash => T("A program running in the background stopped unexpectedly. Windows may have started it again.",
                                    "Arka planda çalışan bir program beklenmedik şekilde durdu. Windows onu yeniden başlatmış olabilir."),
        _ => "",
    };

    public static string KindAdvice(CrashKind k) => k switch
    {
        CrashKind.SuddenReset => T("If you did not press reset: check the power supply (PSU) and power cable, and look for a freeze (RAM/CPU stability, temperatures).",
                                   "Yeniden başlatma tuşuna sen basmadıysan: güç kaynağını (PSU) ve güç kablosunu kontrol et; donmaya neyin yol açtığına bak (RAM/işlemci kararlılığı, sıcaklık)."),
        CrashKind.ShutdownCut => T("Wait until the screen and the lights are off before switching off at the wall. If it happens by itself, turn off Fast Startup (Control Panel › Power Options).",
                                   "Prizden kapatmadan önce ekranın ve ışıkların sönmesini bekle. Kendiliğinden oluyorsa Hızlı Başlatma'yı kapat (Denetim Masası › Güç Seçenekleri)."),
        CrashKind.PowerButton => T("Nothing to fix by itself; if the PC had frozen first, treat it like a freeze.",
                                   "Tek başına düzeltilecek bir şey yok; öncesinde donduysa donma gibi ele al."),
        CrashKind.HardwareError => T("Reset BIOS to defaults, test RAM, check temperatures. For a PCIe device: reseat it and update its firmware.",
                                     "BIOS'u varsayılana al, RAM'i test et, sıcaklıklara bak. PCIe cihazıysa: yuvasına yeniden tak, donanım yazılımını güncelle."),
        CrashKind.GpuReset => T("Reinstall the graphics driver cleanly; remove any GPU overclock; check the card's power cables.",
                                "Ekran kartı sürücüsünü temiz kur; ekran kartı hız aşırtmasını kaldır; kartın güç kablolarını kontrol et."),
        CrashKind.DiskError => T("Back up that disk, then check its health with its maker's tool or CrystalDiskInfo. For a USB drive, try another cable and port.",
                                 "O diskteki verileri yedekle, sonra sağlığını üreticisinin aracıyla ya da CrystalDiskInfo ile kontrol et. USB diskse başka bir kablo ve port dene."),
        CrashKind.AppCrash => T("Update the app. If it keeps crashing, repair or reset it in Settings › Apps, or reinstall it. The same file named every time points at a plug-in or add-on of that app.",
                                "Uygulamayı güncelle. Çökmeye devam ederse Ayarlar › Uygulamalar'dan onar ya da sıfırla, olmazsa yeniden kur. Her seferinde aynı dosyanın adı geçiyorsa sorun o uygulamanın bir eklentisinde olabilir."),
        CrashKind.AppHang => T("Update the app. If it hangs while saving or opening files, the disk or a network drive may be slow; check the Disk errors too.",
                               "Uygulamayı güncelle. Dosya açarken ya da kaydederken donuyorsa disk ya da bir ağ sürücüsü yavaş olabilir; disk hatalarına da bak."),
        CrashKind.ServiceCrash => T("Once is harmless. If it repeats, update or reinstall the program the service belongs to.",
                                    "Bir kez olması zararsızdır. Tekrarlıyorsa hizmetin ait olduğu programı güncelle ya da yeniden kur."),
        _ => "",
    };
}
