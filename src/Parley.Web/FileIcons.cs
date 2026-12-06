namespace Parley.Web;

/// <summary>The outlines of the icons a placed text file's tile and viewer draw, as SVG path data.</summary>
/// <remarks>
/// Drawn as SVG because the console's icon font carries only the icons it already used (<c>IconsAreInTheFontTests</c>),
/// and adding a glyph means rebuilding the font. Material Symbols' outlines, on a 960 unit grid whose top is -960.
/// </remarks>
public static class FileIcons
{
    /// <summary>A document with lines: a Markdown file.</summary>
    public const string Markdown = "M280-280h280v-80H280v80Zm0-160h400v-80H280v80Zm0-160h400v-80H280v80Zm-80 480q-33 0-56.5-23.5T120-200v-560q0-33 23.5-56.5T200-840h560q33 0 56.5 23.5T840-760v560q0 33-23.5 56.5T760-120H200Zm0-80h560v-560H200v560Zm0-560v560-560Z";

    /// <summary>Angle brackets: a text file, which is most often code.</summary>
    public const string Code = "M320-240 80-480l240-240 57 57-184 184 183 183-56 56Zm320 0-57-57 184-184-183-183 56-56 240 240-240 240Z";

    /// <summary>A page with a folded corner: a file too large to show.</summary>
    public const string Page = "M320-240h320v-80H320v80Zm0-160h320v-80H320v80ZM240-80q-33 0-56.5-23.5T160-160v-640q0-33 23.5-56.5T240-880h320l240 240v480q0 33-23.5 56.5T720-80H240Zm280-520v-200H240v640h480v-440H520ZM240-800v200-200 640-640Z";

    /// <summary>Two corners pulled apart: open it larger.</summary>
    public const string Expand = "M120-120v-320h80v184l504-504H520v-80h320v320h-80v-184L256-200h184v80H120Z";

    /// <summary>An arrow into a tray: download.</summary>
    public const string Download = "M480-320 280-520l56-58 104 104v-326h80v326l104-104 56 58-200 200ZM240-160q-33 0-56.5-23.5T160-240v-120h80v120h480v-120h80v120q0 33-23.5 56.5T720-160H240Z";

    /// <summary>Two sheets: copy.</summary>
    public const string Copy = "M360-240q-33 0-56.5-23.5T280-320v-480q0-33 23.5-56.5T360-880h360q33 0 56.5 23.5T800-800v480q0 33-23.5 56.5T720-240H360Zm0-80h360v-480H360v480ZM200-80q-33 0-56.5-23.5T120-160v-560h80v560h440v80H200Zm160-240v-480 480Z";

    /// <summary>An arrow out of a box: open in another application.</summary>
    public const string Open = "M200-120q-33 0-56.5-23.5T120-200v-560q0-33 23.5-56.5T200-840h280v80H200v560h560v-280h80v280q0 33-23.5 56.5T760-120H200Zm188-212-56-56 372-372H560v-80h280v280h-80v-144L388-332Z";

    /// <summary>A picture struck through: an image that was not shown.</summary>
    public const string NotShown = "m840-234-80-80v-446H314l-80-80h526q33 0 56.5 23.5T840-760v526ZM792-56l-64-64H200q-33 0-56.5-23.5T120-200v-528l-64-64 56-56 736 736-56 56ZM240-280l120-160 90 120 33-44-283-283v447h447l-80-80H240Zm297-257ZM424-424Z";

    /// <summary>An arrow curving back: the Inbox's Ask back.</summary>
    /// <remarks>Drawn, because the console's cut-down icon font has no reply arrow.</remarks>
    public const string Reply = "M760-200v-160q0-50-35-85t-85-35H273l144 144-57 56-240-240 240-240 57 56-144 144h367q83 0 141.5 58.5T840-360v160h-80Z";

    /// <summary>A cross: close.</summary>
    public const string Close = "m256-200-56-56 224-224-224-224 56-56 224 224 224-224 56 56-224 224 224 224-56 56-224-224-224 224Z";
}
