using Microsoft.AspNetCore.Mvc;

namespace Blocks.DataTransfer.Mvc;

/// <summary>The answer of a transfer endpoint in the shared wire JSON (camelCase, nulls left out, UTC dates).</summary>
public static class TransferActionResult
{
    public static async Task<IActionResult> JsonAsync<T>(Task<T> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return new JsonResult(await answer.ConfigureAwait(false), DataTransferJson.Options);
    }
}
