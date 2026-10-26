using System.Globalization;

namespace Clinica.Crm;

/// <summary>
/// GET /api/conversations?desde=ISO (out/2026, docs/api-para-os-apps.md): a releitura barata da lista
/// da tela nativa da Recepção. Toda escrita na conversa passa por <c>Store.Save</c>, que carimba
/// <see cref="Conversation.UpdatedAt"/> — mensagem nova, relatório de entrega (entregue, lida, falhou),
/// assumir, transferir, encerrar, reabrir, ligar ficha, nota. A marca de leitura (read_markers) é de
/// cada pessoa e NÃO carimba: o "unread" lido noutro aparelho só aparece na próxima lista inteira.
/// </summary>
public static class ListaDesde
{
    /// <summary>
    /// A janela de sobreposição. <c>Store.Save</c> carimba UpdatedAt ANTES de a transação confirmar:
    /// uma escrita carimbada às 12:00:00,000 e confirmada às 12:00:00,050 é invisível a uma leitura
    /// que começou às 12:00:00,020 — e o "desde" seguinte (12:00:00,020) já a deixaria para trás para
    /// sempre. Por isso a resposta repete o que mudou nos últimos segundos antes do "desde": o app junta
    /// por Id, e repetir uma linha custa nada; perder o tick de "lida" é o defeito que a tela veria.
    /// </summary>
    public static readonly TimeSpan Margem = TimeSpan.FromSeconds(5);

    /// <summary>A conversa entra na resposta do "desde"?</summary>
    public static bool Mudou(Conversation c, DateTimeOffset desde) => c.UpdatedAt > desde - Margem;

    /// <summary>
    /// A etiqueta do @SemDor (<see cref="SemDorTriagem"/>) é guardada FORA da conversa e não carimba UpdatedAt
    /// (a secretária no meio de uma resposta não recebe "a conversa mudou"). Quem pede o "desde" recebe a
    /// conversa de novo quando a etiqueta nasceu depois dele — com a mesma margem.
    /// </summary>
    public static bool Mudou(SemDorTriagem t, DateTimeOffset desde) => t.Em > desde - Margem;

    /// <summary>
    /// Lê o "desde" (ISO-8601; sem fuso = UTC). Um "+" não codificado na URL chega como espaço
    /// ("…T12:00:00 00:00"): o espaço volta a ser "+". Nulo = inválido (a rota responde 400).
    /// </summary>
    public static DateTimeOffset? Ler(string texto)
    {
        var t = texto.Trim().Replace(' ', '+');
        return t.Length is > 0 and <= 64 && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }
}
