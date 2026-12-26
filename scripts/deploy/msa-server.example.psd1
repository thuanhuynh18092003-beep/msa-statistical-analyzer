# TASK-033: mẫu tham số máy chủ MSA. Chép thành msa-<môi trường>.psd1 trên máy chủ (KHÔNG commit bản có giá trị thật nếu chứa thông tin nội bộ),
# điền các giá trị <...> theo docs/operations/thong-tin-can-nha-may.md. Không đặt mật khẩu trong tệp này.
#
# Dùng:
#   $cfg = Import-PowerShellDataFile .\msa-staging.psd1
#   $i = $cfg.Install; .\Install-MsaIisServer.ps1 @i -CheckOnly      # rồi -WhatIf, rồi chạy thật
#   $d = $cfg.Deploy;  .\Deploy-MsaRelease.ps1 @d -PackageZip <gói>.zip
#   $b = $cfg.Backup;  .\Register-MsaBackupTasks.ps1 @b
#   $m = $cfg.Monitor; .\Test-MsaHealth.ps1 @m
@{
    Install = @{
        SiteName              = 'MSA'
        AppPoolName           = 'MSA'
        HostName              = '<msa.mien-noi-bo>'          # PO-T2: tên DNS cố định (cũng là gốc URL tra cứu QR, ADR-007 Phần C)
        AdditionalHostNames   = @('<TEN-MAY-CHU>')           # tên ngắn nếu người dùng gõ; mỗi tên phải có trong SAN của chứng chỉ
        CertificateThumbprint = '<40 ký tự hex>'             # chứng chỉ CA nội bộ trong LocalMachine\My (PO-T2)
        HttpsPort             = 443
        HttpRedirectPort      = 80                           # 0 nếu IT đóng cổng 80
        AppRoot               = 'D:\Apps\MSA'
        DataDir               = 'D:\MSAData'
        LogDir                = 'D:\MSALogs'
        BackupDir             = 'E:\MSABackup'                # ổ vật lý khác ổ CSDL
        BackupAccount         = '<MIEN\svc-msa-backup>'      # tài khoản dịch vụ sao lưu (Log on as a batch job)
        FontPath              = 'C:\Windows\Fonts\arial.ttf'
        HstsMaxAgeDays        = 1                            # sau 2 tuần ổn định: 365 (ADR-004 §4.3)
        CookieSecurePolicy    = 'SameAsRequest'              # đổi 'Always' sau khi kiểm http -> https (deployment.md §6)
        IdleTimeoutMinutes    = 30
        AbsoluteTimeoutHours  = 12
        MaxConnections        = 500
    }
    Deploy = @{
        AppRoot      = 'D:\Apps\MSA'
        DatabasePath = 'D:\MSAData\msa-analyzer.db'
        BackupDir    = 'E:\MSABackup'
        HealthUrl    = 'https://<msa.mien-noi-bo>/healthz'
        HostingMode  = 'IIS'
        AppPoolName  = 'MSA'
        KeepReleases = 3
    }
    Backup = @{
        Account          = '<MIEN\svc-msa-backup>'
        BackupToolPath   = 'D:\Apps\MSA\tools\MSA.Backup\MSA.Backup.exe'
        DatabasePath     = 'D:\MSAData\msa-analyzer.db'
        BackupDir        = 'E:\MSABackup'
        VerifyScriptPath = 'D:\Apps\MSA\ops\Test-MsaBackupStatus.ps1'
        IntradayKeepDays = 7
        DailyKeep        = 14
        WeeklyKeep       = 8
        MonthlyKeep      = 12
    }
    Monitor = @{
        BaseUrl        = 'https://<msa.mien-noi-bo>'
        DatabasePath   = 'D:\MSAData\msa-analyzer.db'
        LogDir         = 'D:\MSALogs'
        BackupDir      = 'E:\MSABackup'
        EventLogSource = 'MSA.Monitor'
    }
}
