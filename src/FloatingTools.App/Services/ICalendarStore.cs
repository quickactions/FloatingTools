using FloatingTools.App.Models;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.Services;

public interface ICalendarStore
{
    Task<CalendarState> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(
        CalendarState state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="SaveAsync"/> for a Controller step: <paramref name="authority"/> is asked again after
    /// the store's own last wait, right before what was saved is replaced. Revoked by then: throws
    /// <see cref="OperationCanceledException"/>, and what was saved stays as it was. A store that does
    /// not say how it does this saves nothing for a Controller step.
    /// </summary>
    Task SaveForStepAsync(CalendarState state, ControllerStepAuthority authority) =>
        throw new NotSupportedException("This calendar store does not save for a Controller step.");
}
