using System.Security.Cryptography;
using FloatingTools.App.Services.History;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// A change the Controller made to content that recorded a step in an item history (an event it
/// added to the Calendar): the one step a Controller Undo may take back, for the AI Menu program
/// it was made for, and only while it is still the latest step of its history.
/// </summary>
public sealed record ControllerReceipt(
    string Id,
    HistoryContext Context,
    IReversibleAction Action,
    string? ClientPath,
    string English,
    string Hebrew,
    string? Detail);

/// <summary>
/// The receipts of this session (in memory only; none survive a restart, like the item history
/// itself). Each is used once; the oldest are dropped beyond <see cref="Capacity"/>. An Undo of the
/// owner's own changes has no receipt, so it can never be asked for from the Controller.
/// </summary>
public sealed class ControllerReceipts
{
    public const int Capacity = 20;

    private readonly List<ControllerReceipt> _receipts = [];
    private readonly Lock _gate = new();

    public ControllerReceipt Issue(HistoryContext context, IReversibleAction action, string? clientPath, string english, string hebrew, string? detail)
    {
        ArgumentNullException.ThrowIfNull(action);
        var receipt = new ControllerReceipt(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), context, action, clientPath, english, hebrew, detail);
        lock (_gate)
        {
            _receipts.Add(receipt);
            if (_receipts.Count > Capacity) _receipts.RemoveAt(0);
        }

        return receipt;
    }

    /// <summary>The receipt, when it exists, belongs to <paramref name="context"/> and was issued to <paramref name="clientPath"/>.</summary>
    public ControllerReceipt? Find(string id, HistoryContext context, string? clientPath)
    {
        lock (_gate)
        {
            return _receipts.FirstOrDefault(receipt => string.Equals(receipt.Id, id, StringComparison.Ordinal)
                && receipt.Context == context
                && receipt.ClientPath is not null && clientPath is not null
                && string.Equals(receipt.ClientPath, clientPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void Remove(string id)
    {
        lock (_gate) _receipts.RemoveAll(receipt => string.Equals(receipt.Id, id, StringComparison.Ordinal));
    }
}
