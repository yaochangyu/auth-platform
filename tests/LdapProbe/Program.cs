using System.Diagnostics;
using LdapProbe;

// LDAP 逾時與 CA 由行程環境變數 LDAPNETWORK_TIMEOUT、LDAPTLS_CACERT 決定。
// bind <host> <port> <dn> <password>：輸出「<result code|0> <毫秒>」。
// flow <host> <port> <serviceDn> <servicePasswordFile> <userDn> <password> <newPassword>：服務 bind、本人改密碼、新密碼 bind。
if (args is ["bind", var host, var port, var dn, var password])
{
    var watch = Stopwatch.StartNew();
    var code = 0;
    try
    {
        using var connection = Ldap.Connect(host, int.Parse(port));
        Ldap.Bind(connection, dn, password);
    }
    catch (Exception exception) when (Ldap.ResultCode(exception) is { } resultCode)
    {
        code = resultCode;
    }

    Console.WriteLine($"{code} {watch.ElapsedMilliseconds}");
    return 0;
}

if (args is ["flow", var server, var serverPort, var serviceDn, var passwordFile, var userDn, var current, var next])
{
    using (var service = Ldap.Connect(server, int.Parse(serverPort)))
    {
        Ldap.Bind(service, serviceDn, File.ReadAllText(passwordFile));
        Console.WriteLine("service-bind ok");
    }

    using (var user = Ldap.Connect(server, int.Parse(serverPort)))
    {
        Ldap.Bind(user, userDn, current);
        Ldap.ChangePassword(user, current, next);
        Console.WriteLine("change-password ok");
    }

    using (var user = Ldap.Connect(server, int.Parse(serverPort)))
    {
        Ldap.Bind(user, userDn, next);
        Console.WriteLine("new-password-bind ok");
    }

    return 0;
}

Console.Error.WriteLine("用法：bind|flow …");
return 2;
