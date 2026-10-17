using Clinica.Crm;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Clinica.Crm.Tests;

// tools/crm-contas.py gera o hash em Python; quem confere no login é o PasswordHasher do
// ASP.NET. Se um dos dois mudar de formato, a secretária não entra — e nenhum outro teste
// veria, porque os demais geram o hash pelo próprio .NET. Este hash foi produzido pelo
// script com sal fixo (bytes 0..15) e a senha abaixo.
public sealed class AccountsToolTests
{
    const string HashDoScript = "AQAAAAIAAYagAAAAEAABAgMEBQYHCAkKCwwNDg+b106GOA1cOoFKDrwQWLIT+pGNnvaz7yXu6fUXywWTrw==";

    [Fact] public void O_hash_do_script_entra_no_login_do_CRM()
    {
        var agent = new Agent("ana", "Ana", HashDoScript);
        var hasher = new PasswordHasher<Agent>();
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(agent, HashDoScript, "senha-de-teste-123"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(agent, HashDoScript, "outra-senha"));
    }
}
