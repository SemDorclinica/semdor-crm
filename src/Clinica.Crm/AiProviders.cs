using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clinica.Crm;

// Counts attempts before the network request, including ambiguous failures. Restarting does not reset the limit.
public sealed class AiDailyUsage
{
    public int Attempts { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public decimal EstimatedCostUsd { get; set; }
    public string LastLimitMessage { get; set; } = "";
    public DateTimeOffset? LastLimitAt { get; set; }
}

public sealed partial class Store
{
    public AiDailyUsage OpenAiUsage() { using var db = Open(); return FlowRead<AiDailyUsage>(db, "openai-usage", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd")) ?? new(); }
    internal string ReserveOpenAiCall(int limit) => Write(db => {
        var day = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd");
        var usage = FlowRead<AiDailyUsage>(db, "openai-usage", day) ?? new();
        if (usage.Attempts >= limit) throw new CrmException(429, "Limite diário de testes da OpenAI atingido. Continue com a recepção ou revise o limite da implantação.");
        usage.Attempts++;
        FlowPut(db, "openai-usage", day, usage);
        return day;
    });
    internal void RecordOpenAiUsage(string day, AiRun run) => Write(db => {
        var usage = FlowRead<AiDailyUsage>(db, "openai-usage", day) ?? new();
        usage.InputTokens += run.InputTokens; usage.OutputTokens += run.OutputTokens;
        usage.EstimatedCostUsd += run.EstimatedCostUsd ?? 0;
        usage.LastLimitMessage = ""; usage.LastLimitAt = null;
        FlowPut(db, "openai-usage", day, usage); return true;
    });
    internal void RecordOpenAiLimit(string day, string message) => Write(db => {
        var usage = FlowRead<AiDailyUsage>(db, "openai-usage", day) ?? new();
        usage.LastLimitMessage = message; usage.LastLimitAt = DateTimeOffset.UtcNow;
        FlowPut(db, "openai-usage", day, usage); return true;
    });
}

public sealed partial class ReceptionAi
{
    private HttpClient OpenAiClient() {
        var client = clients.CreateClient("openai");
        client.BaseAddress = new("https://api.openai.com/v1/");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", environment["OPENAI_API_KEY"]);
        return client;
    }

    private static async Task CheckOpenAiResponse(HttpResponseMessage response, CancellationToken ct) {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.TooManyRequests) {
            try {
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var error = body.RootElement.GetProperty("error");
                var code = error.GetProperty("code").GetString();
                if (code == "insufficient_quota") throw new CrmException(429, "A cota ou os créditos da API OpenAI se esgotaram. Confira o faturamento e os limites do projeto.");
                if (code == "rate_limit_exceeded") {
                    var detail = error.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "";
                    var large = detail.Contains("Request too large", StringComparison.OrdinalIgnoreCase);
                    var retry = Regex.Match(detail, @"(?i)try again in ((?:\d+(?:\.\d+)?(?:ms|[hms])){1,6})");
                    throw new CrmException(429, large ? "A solicitação excedeu o limite de tokens do projeto OpenAI. Reduza o contexto ou revise os limites do projeto." :
                        "A OpenAI atingiu um limite temporário de requisições ou tokens." + (retry.Success ? " O provedor indica nova tentativa em " + retry.Groups[1].Value + "." : " Aguarde antes de tentar novamente."));
                }
            } catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        // Provider bodies can echo inputs. Never propagate them, headers or credentials to the UI/logs.
        throw new CrmException(response.StatusCode == HttpStatusCode.TooManyRequests ? 429 : 503,
            response.StatusCode switch {
                HttpStatusCode.Unauthorized => "A OpenAI recusou a chave. Verifique a chave configurada no servidor.",
                HttpStatusCode.Forbidden or HttpStatusCode.NotFound => "O GPT-6 Luna não está disponível para este projeto. Confira o acesso ao modelo na OpenAI.",
                HttpStatusCode.TooManyRequests => "A OpenAI atingiu um limite de uso ou de créditos. Confira o faturamento e tente novamente mais tarde.",
                _ => "A OpenAI não concluiu a solicitação. O atendimento humano continua disponível."
            });
    }

    private async Task<object> OpenAiConnection(CancellationToken ct) {
        if (!Configured) return new { connected = false, message = "Chave da OpenAI ainda não configurada no servidor.", models = Array.Empty<string>() };
        try {
            using var client = OpenAiClient();
            using var response = await client.GetAsync("models/gpt-6-luna", ct);
            await CheckOpenAiResponse(response, ct);
            return new { connected = true, message = "OpenAI conectada; GPT-6 Luna disponível. Execute uma pergunta para validar geração e créditos.", models = new[] { "gpt-6-luna" } };
        } catch (CrmException e) {
            return new { connected = false, message = e.Message, models = Array.Empty<string>() };
        } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) {
            return new { connected = false, message = "OpenAI indisponível. O atendimento humano continua disponível.", models = Array.Empty<string>() };
        }
    }

    private async Task<AiModelAnswer?> ModelAnswer(AiConfig config, List<AiChat> messages, object schema, AiRun run, CancellationToken ct) {
        using var localClient = Client();
        using var localResponse = await localClient.PostAsJsonAsync("api/chat", new { model = config.Model, stream = false, think = false, format = schema,
            options = new { temperature = 0, num_ctx = 8192, num_predict = 600 }, messages = messages.Select(m => new { role = m.Role, content = m.Content }) }, ct);
        localResponse.EnsureSuccessStatusCode();
        using var localBody = JsonDocument.Parse(await localResponse.Content.ReadAsStringAsync(ct));
        run.ModelCalled = true;
        run.InputTokens = localBody.RootElement.TryGetProperty("prompt_eval_count", out var input) ? input.GetInt32() : 0;
        run.OutputTokens = localBody.RootElement.TryGetProperty("eval_count", out var output) ? output.GetInt32() : 0;
        return JsonSerializer.Deserialize<AiModelAnswer>(localBody.RootElement.GetProperty("message").GetProperty("content").GetString()!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }
}
