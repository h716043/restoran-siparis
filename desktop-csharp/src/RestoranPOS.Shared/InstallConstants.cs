namespace RestoranPOS.Shared;

/// <summary>RestoranPOS masaüstü kurulumu ve servis yöneticisi için ortak sabitler.</summary>
public static class InstallConstants
{
    public const int WebServerPort = 5439;
    public const int WhatsAppPort = 3001;

    public const string DefaultInstallDir = @"C:\RestoranPOS";
    public const string ManagerExeName = "RestoranPOS.exe";
    public const string SetupExeName = "RestoranPOS_Kurulum_Setup.exe";
    public const string RegistryRunValueName = "RestoranPOS";
    public const string FirewallRuleName = "RestoranPOS Web & LAN Sunucu (Port 5439)";
    public const string DesktopShortcutName = "RestoranPOS Yönetim & Kasa.lnk";
    public const string StartMenuShortcutName = "RestoranPOS.lnk";
    public const string PipeName = "RestoranPOS_Manager_IPC_v1";
    public const string MutexName = @"Local\RestoranPOS_Manager_SingleInstance_v1";
}
