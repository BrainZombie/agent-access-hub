using System.Text;
using System.Text.Json;

namespace StrataOps.Core;

public sealed partial class HttpProbeClient
{
    public LivenessResult SendLivenessPrompt(int port, string modelId, string conversationId, int timeoutMs = 60000)
    {
        try
        {
            var payload = new
            {
                model = modelId,
                conversation_id = conversationId,
                max_tokens = 16,
                temperature = 0,
                messages = new[]
                {
                    new { role = "user", content = "ping" }
                }
            };

            string jsonPayload = JsonSerializer.Serialize(payload);
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var cts = new CancellationTokenSource(timeoutMs);
            using var resp = SharedHttp.PostAsync($"http://127.0.0.1:{port}/v1/chat/completions", content, cts.Token)
                .GetAwaiter().GetResult();

            string body = resp.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
            {
                string snippet = body.Length > 240 ? body[..240] : body;
                return new LivenessResult
                {
                    Ok = false,
                    Error = $"HTTP {(int)resp.StatusCode}: {snippet}"
                };
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new LivenessResult { Ok = false, Error = "Invalid JSON root in completion response." };
            }

            int predictedN = 0;
            double predictedMs = 0;
            double promptMs = 0;
            double decodeTokPerSec = 0;

            if (JsonRead.TryGetObject(root, "timings", out var timings))
            {
                predictedN = JsonRead.GetInt(timings, "predicted_n") ?? 0;
                predictedMs = JsonRead.GetDouble(timings, "predicted_ms") ?? 0;
                promptMs = JsonRead.GetDouble(timings, "prompt_ms") ?? 0;
                if (predictedN > 0 && predictedMs > 0)
                {
                    decodeTokPerSec = Math.Round(predictedN / (predictedMs / 1000.0), 2);
                }
                else
                {
                    decodeTokPerSec = JsonRead.GetDouble(timings, "predicted_per_second") ?? 0;
                }
            }

            if (predictedN == 0 && JsonRead.TryGetObject(root, "usage", out var usage))
            {
                predictedN = JsonRead.GetInt(usage, "completion_tokens") ?? 0;
            }

            bool hasChoices = root.TryGetProperty("choices", out var choices) &&
                              choices.ValueKind == JsonValueKind.Array &&
                              choices.GetArrayLength() > 0;

            if (predictedN <= 0 && !hasChoices)
            {
                return new LivenessResult
                {
                    Ok = false,
                    Error = "Completion response returned no choices or predicted tokens."
                };
            }

            return new LivenessResult
            {
                Ok = true,
                PredictedN = predictedN,
                PredictedMs = predictedMs,
                PromptMs = promptMs,
                DecodeTokPerSec = decodeTokPerSec
            };
        }
        catch (OperationCanceledException)
        {
            return new LivenessResult
            {
                Ok = false,
                Error = $"Liveness probe timed out after {timeoutMs}ms."
            };
        }
        catch (Exception ex)
        {
            return new LivenessResult
            {
                Ok = false,
                Error = ex.Message
            };
        }
    }
}
