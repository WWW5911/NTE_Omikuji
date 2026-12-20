using Microsoft.AspNetCore.Components;
using NteOmikuji.Core.Localization;

namespace NteOmikuji.App.Components;

/// <summary>
/// The base of every page part. The layout cascades the interface text, and a new
/// language is a new instance, so changing it re-renders everything that shows text.
/// </summary>
public abstract class LocalizedComponent : ComponentBase
{
    [CascadingParameter]
    public UiText L { get; set; } = UiText.Current;
}
