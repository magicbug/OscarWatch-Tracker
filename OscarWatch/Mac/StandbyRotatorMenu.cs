namespace OscarWatch;

/// <summary>
/// macOS ignores <see cref="Avalonia.Controls.NativeMenuItem.IsVisible"/> on a menu-bar title.
/// AppKit does not apply <c>NSMenuItem.hidden</c> there, so the Rotator title is taken out of the
/// menu until Standby and then put back in its original place.
/// </summary>
internal static class StandbyRotatorMenu
{
    public static int RemoveUntilNeeded<T>(IList<T> items, T item)
    {
        var index = items.IndexOf(item);
        if (index >= 0)
            items.RemoveAt(index);

        return index;
    }

    public static void Sync<T>(IList<T> items, T item, int insertIndex, bool show)
    {
        if (insertIndex < 0)
            return;

        var present = items.Contains(item);
        if (show && !present)
            items.Insert(Math.Min(insertIndex, items.Count), item);
        else if (!show && present)
            items.Remove(item);
    }
}
