using System.Diagnostics;
using System.Security.Cryptography;
using DualPlay.Service.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace DualPlay.Service.Session;

public sealed record HiddenUserCredentials(string Username, string Password);

/// <summary>
/// Cria e oculta o usuário local dedicado DualPlay_TV para sessões isoladas e gerencia credencial RDP loopback.
/// </summary>
public sealed class HiddenLocalUserManager
{
    public const string DefaultUsername = "DualPlay_TV";
    public const string LoopbackCredentialTarget = "TERMSRV/127.0.0.2";
    private readonly ILogger<HiddenLocalUserManager> _logger;

    public HiddenLocalUserManager(ILogger<HiddenLocalUserManager> logger)
    {
        _logger = logger;
    }

    public string EnsureHiddenUserExists(string? password = null)
        => EnsureHiddenUserWithCredentials(password).Username;

    public HiddenUserCredentials EnsureHiddenUserWithCredentials(string? password = null)
    {
        var effectivePassword = password ?? GenerateSessionPassword();

        var existing = NativeMethods.NetUserGetInfo(null, DefaultUsername, 1, out var bufPtr);
        if (existing == 0 && bufPtr != IntPtr.Zero)
        {
            NativeMethods.NetApiBufferFree(bufPtr);
            HideFromLogonScreen(DefaultUsername);
            return new HiddenUserCredentials(DefaultUsername, effectivePassword);
        }

        var userInfo = new NativeMethods.USER_INFO_1
        {
            usri1_name = DefaultUsername,
            usri1_password = effectivePassword,
            usri1_priv = NativeMethods.USER_PRIV_USER,
            usri1_comment = "Conta isolada gerenciada pelo DualPlay para sessao da TV",
            usri1_flags = NativeMethods.UF_SCRIPT | NativeMethods.UF_DONT_EXPIRE_PASSWD
        };

        var addResult = NativeMethods.NetUserAdd(null, 1, ref userInfo, out _);
        if (addResult != 0 && addResult != 2224) // 2224 = NERR_UserExists
        {
            _logger.LogWarning("NetUserAdd para {User} retornou código {Code}.", DefaultUsername, addResult);
        }
        else
        {
            var member = new NativeMethods.LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = DefaultUsername };
            NativeMethods.NetLocalGroupAddMembers(null, "Remote Desktop Users", 3, ref member, 1);
            HideFromLogonScreen(DefaultUsername);
        }

        return new HiddenUserCredentials(DefaultUsername, effectivePassword);
    }

    public void StoreRdpLoopbackCredential(string username, string password)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmdkey.exe",
                Arguments = $"/generic:{LoopbackCredentialTarget} /user:{username} /pass:\"{password}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            proc?.WaitForExit(3000);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível salvar credencial RDP via cmdkey.");
        }
    }

    public void RemoveRdpLoopbackCredential()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmdkey.exe",
                Arguments = $"/delete:{LoopbackCredentialTarget}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            proc?.WaitForExit(3000);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Não foi possível remover credencial RDP via cmdkey.");
        }
    }

    private void HideFromLogonScreen(string username)
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList",
                writable: true);
            key?.SetValue(username, 0, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Sem permissão para ocultar {User} no SpecialAccounts\\UserList.", username);
        }
    }

    private static string GenerateSessionPassword()
    {
        Span<byte> bytes = stackalloc byte[18];
        RandomNumberGenerator.Fill(bytes);
        return $"Dp!{Convert.ToBase64String(bytes)}9a";
    }
}
