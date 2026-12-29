using System.Windows.Media;

namespace AudioPilot.Controls;

public static class AppMenuGlyphs
{
    public static Geometry Window { get; } = Create("M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,5.5 H14.5");
    public static Geometry RestoreWindow { get; } = Create("M1.5,5.5 H10.5 V14 H1.5 Z M5,5.5 V2 H14.5 V10.5 H10.5 M1.5,8 H10.5");
    public static Geometry Search { get; } = Create("M11.5,6.5 A5,5 0 1 1 1.5,6.5 A5,5 0 1 1 11.5,6.5 M10,10 L14.5,14.5");
    public static Geometry Eye { get; } = Create("M1,8 Q8,-2 15,8 Q8,18 1,8 Z M10,8 A2,2 0 1 1 6,8 A2,2 0 1 1 10,8");
    public static Geometry Folder { get; } = Create("M1,3 H6 L8,5 H15 V13.5 H1 Z M1,7 H15");
    public static Geometry Globe { get; } = Create("M1,8 A7,7 0 1 1 15,8 A7,7 0 1 1 1,8 M1,8 H15 M8,1 C4,4 4,12 8,15 C12,12 12,4 8,1 Z");
    public static Geometry ExternalLink { get; } = Create("M7,3 H2 V14 H13 V9 M7,9 L14,2 M9,2 H14 V7");
    public static Geometry Pin { get; } = Create("M5,1.5 H11 M6,1.5 V6 L3.5,9 H12.5 L10,6 V1.5 M8,9 V14.5");

    public static Geometry Output { get; } = Create("M1.5,6 H4.5 L8,2.5 V13.5 L4.5,10 H1.5 Z M10,5 C12,7 12,9 10,11 M12,3 C15,6 15,10 12,13");

    public static Geometry Input { get; } = Create("M8,1.5 C6.3,1.5 5,2.8 5,4.5 V8 C5,9.7 6.3,11 8,11 C9.7,11 11,9.7 11,8 V4.5 C11,2.8 9.7,1.5 8,1.5 Z M3,8 C3,11 5,13 8,13 C11,13 13,11 13,8 M8,13 V15 M5,15 H11");

    public static Geometry Import { get; } = Create("M2,10 V14 H14 V10 M8,1.5 V10.5 M4,6.5 L8,10.5 L12,6.5");
    public static Geometry Export { get; } = Create("M2,10 V14 H14 V10 M8,11 V2 M4,6 L8,2 L12,6");

    public static Geometry Clock { get; } = Create("M8,1.5 A6.5,6.5 0 1 1 8,14.5 A6.5,6.5 0 1 1 8,1.5 M8,4 V8 L11,10");

    public static Geometry Routine { get; } = Create("M5,3 L13,8 L5,13 Z");

    public static Geometry AppGroups { get; } = Create("M2,2 H6.5 V6.5 H2 Z M9.5,2 H14 V6.5 H9.5 Z M2,9.5 H6.5 V14 H2 Z M9.5,9.5 H14 V14 H9.5 Z");
    public static Geometry QuickMixer { get; } = Create("M2,4 H14 M2,8 H14 M2,12 H14 M5,2 V6 M11,6 V10 M7,10 V14");
    public static Geometry MixBalance { get; } = Create("M4,5 L1,8 L4,11 M1,8 H6.5 M6.5,3 H9.5 V13 H6.5 Z M9.5,8 H15 M12,5 L15,8 L12,11");
    public static Geometry VolumeMixer { get; } = Create("M3,1 V9 M3,12 V15 M1,9 H5 V12 H1 Z M8,1 V4 M8,7 V15 M6,4 H10 V7 H6 Z M13,1 V8 M13,11 V15 M11,8 H15 V11 H11 Z");
    public static Geometry Settings { get; } = Create("M6.5,1 H9.5 L10,3 L11.5,4 L13.4,3.3 L15,6 L13.5,7.3 V8.7 L15,10 L13.4,12.7 L11.5,12 L10,13 L9.5,15 H6.5 L6,13 L4.5,12 L2.6,12.7 L1,10 L2.5,8.7 V7.3 L1,6 L2.6,3.3 L4.5,4 L6,3 Z M10.3,8 A2.3,2.3 0 1 1 5.7,8 A2.3,2.3 0 1 1 10.3,8");
    public static Geometry WindowsAudio { get; } = Create("M8,11 H1 V2 H14 V5 M5,11 V14 M2.5,14 H7.5 M14.5,6 V15 L11.5,12.5 H9 V8.5 H11.5 Z");
    public static Geometry Bluetooth { get; } = Create("M3,4 L12,12 L8,15 V1 L12,4 L3,12");
    public static Geometry MicrophonePrivacy { get; } = Create("M3,3 A2,2 0 0 1 7,3 V6 A2,2 0 0 1 3,6 Z M1,6 Q1,10 5,10 Q6.5,10 7,9.5 M5,10 V14 M2.5,14 H7.5 M9,7 L12,5.5 L15,7 V10 Q15,13 12,15 Q9,13 9,10 Z");
    public static Geometry Workflow { get; } = Create("M1.5,1.5 H6.5 V6.5 H1.5 Z M9.5,9.5 H14.5 V14.5 H9.5 Z M4,6.5 V10 Q4,12 6,12 H9.5");

    public static Geometry Exit { get; } = Create("M2,1.5 H9 V14.5 H2 Z M7,8 H15 M12,5 L15,8 L12,11");

    public static Geometry Stop { get; } = Create("M3,3 H13 V13 H3 Z");

    public static Geometry SetDefault { get; } = Create("M8,1.5 A6.5,6.5 0 1 1 8,14.5 A6.5,6.5 0 1 1 8,1.5 M8,4.5 A3.5,3.5 0 1 1 8,11.5 A3.5,3.5 0 1 1 8,4.5 M8,7 V9 M7,8 H9");

    public static Geometry Undo { get; } = Create("M6,3.5 L2.5,7 L6,10.5 M3,7 H9.5 C12,7 13.5,8.5 13.5,11.5");

    public static Geometry Redo { get; } = Create("M10,3.5 L13.5,7 L10,10.5 M13,7 H6.5 C4,7 2.5,8.5 2.5,11.5");

    public static Geometry Cut { get; } = Create("M4,2.5 A2,2 0 1 1 4,6.5 A2,2 0 1 1 4,2.5 M4,9.5 A2,2 0 1 1 4,13.5 A2,2 0 1 1 4,9.5 M5.7,5.5 L13.5,12.5 M5.7,10.5 L13.5,3.5");

    public static Geometry Copy { get; } = Create("M5,5 H14 V14 H5 Z M2,2 H11 V5 M2,2 V11 H5");

    public static Geometry Paste { get; } = Create("M5,3 H3 V14 H13 V3 H11 M6,1.5 H10 V4.5 H6 Z M6,8 H10 M6,11 H10");

    public static Geometry Delete { get; } = Create("M3,4 H13 M6,4 V2 H10 V4 M4.5,4 L5,14 H11 L11.5,4 M7,6.5 V11.5 M9,6.5 V11.5");

    public static Geometry SelectAll { get; } = Create("M2,6 V2 H6 M10,2 H14 V6 M14,10 V14 H10 M6,14 H2 V10 M5,8 L7,10 L11,6");

    public static Geometry Duplicate { get; } = Create("M5,5 H14 V14 H5 Z M2,2 H11 V5 M2,2 V11 H5 M9.5,7 V11.5 M7.25,9.25 H11.75");

    public static Geometry MoveUp { get; } = Create("M3,7 L8,2 L13,7 M8,2 V14");
    public static Geometry MoveDown { get; } = Create("M3,9 L8,14 L13,9 M8,2 V14");
    public static Geometry OutputMuted { get; } = Create("M1.5,6 H4.5 L8,2.5 V13.5 L4.5,10 H1.5 Z M10,5 L15,11 M15,5 L10,11");
    public static Geometry InputMuted { get; } = Create("M8,1.5 C6.3,1.5 5,2.8 5,4.5 V8 C5,9.7 6.3,11 8,11 C9.7,11 11,9.7 11,8 V4.5 C11,2.8 9.7,1.5 8,1.5 Z M3,8 C3,11 5,13 8,13 C11,13 13,11 13,8 M8,13 V15 M5,15 H11 M1,1 L15,15");
    public static Geometry Gamepad { get; } = Create("M5,3.5 H11 Q13,3.5 14,7 L15,11 Q15,14.5 12.5,13 L10,10.5 H6 L3.5,13 Q1,14.5 1,11 L2,7 Q3,3.5 5,3.5 Z M3.5,7 H6.5 M5,5.5 V8.5 M9.5,8 H10.5 M11,6 H12");
    public static Geometry Headset { get; } = Create("M2,9 V7 A6,6 0 0 1 14,7 V9 M2,7.5 H5 V12 H2 Z M11,7.5 H14 V12 H11 Z M13.5,12 Q13.5,15 9,15 H7");
    public static Geometry Moon { get; } = Create("M7,1.5 A6.7,6.7 0 1 0 14.5,10 A6.5,6.5 0 0 1 7,1.5 Z");
    public static Geometry Routing { get; } = Create("M1,8 H4 Q6,8 6,6 Q6,3 9,3 H14 M11,0.5 L14,3 L11,5.5 M4,8 Q6,8 6,10 Q6,13 9,13 H14 M11,10.5 L14,13 L11,15.5");
    public static Geometry Ducking { get; } = Create("M3,3 A2,2 0 0 1 7,3 V6 A2,2 0 0 1 3,6 Z M1,6 A4,4 0 0 0 9,6 M5,10 V14 M2.5,14 H7.5 M12.5,3 V12 M10,9.5 L12.5,12 L15,9.5");
    public static Geometry Headphones { get; } = Create("M2,9 V7 A6,6 0 0 1 14,7 V9 M2,8 H5 V14 H2 Z M11,8 H14 V14 H11 Z");
    public static Geometry HeadphonesMuted { get; } = Create("M2,9 V7 A6,6 0 0 1 14,7 V9 M2,8 H5 V14 H2 Z M11,8 H14 V14 H11 Z M1,1 L15,15");
    public static Geometry Play { get; } = Create("M3,2 L13,8 L3,14 Z");
    public static Geometry Pause { get; } = Create("M4,2 V14 M12,2 V14");
    public static Geometry Next { get; } = Create("M2,2 L11,8 L2,14 Z M13,2 V14");
    public static Geometry Previous { get; } = Create("M14,2 L5,8 L14,14 Z M3,2 V14");
    public static Geometry SeekForward { get; } = Create("M1,3 L7,8 L1,13 Z M9,3 L15,8 L9,13 Z");
    public static Geometry SeekBackward { get; } = Create("M15,3 L9,8 L15,13 Z M7,3 L1,8 L7,13 Z");
    public static Geometry Information { get; } = Create("M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 M8,7 V12 M8,4 V5");
    public static Geometry Warning { get; } = Create("M8,1 L15,14 H1 Z M8,5 V9 M8,11 V12");
    public static Geometry Error { get; } = Create("M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 M5.5,5.5 L10.5,10.5 M5.5,10.5 L10.5,5.5");
    public static Geometry Media { get; } = Create("M6,11 V3 L13,1 V9 M6,11 A2,2 0 1 1 2,11 A2,2 0 1 1 6,11 M13,9 A2,2 0 1 1 9,9 A2,2 0 1 1 13,9");
    public static Geometry Close { get; } = Create("M4,4 L12,12 M12,4 L4,12");
    public static Geometry Edit { get; } = Create("M2.5,13.5 L4,9.5 L11.5,2 L14,4.5 L6.5,12 Z M10,3.5 L12.5,6");
    public static Geometry Check { get; } = Create("M2.5,8.5 L6.5,12.5 L13.5,3.5");
    public static Geometry Refresh { get; } = Create("M13.5,8 A5.5,5.5 0 1 1 11.9,4.1 M13.5,1.5 V4.5 H10.5");

    private static Geometry Create(string data)
    {
        Geometry geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
