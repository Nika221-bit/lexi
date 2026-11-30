using System;
using System.Collections.Generic;

namespace lexi
{
    public class Clip
    {
        public string FilePath = "";
        public TimeSpan Duration, In, Out;
        public double Speed = 1, Volume = 1, Brightness = 0, Contrast = 1, Saturation = 1;
        public double Scale = 1, Rotation = 0, PosX = 0, PosY = 0;
        public bool FlipH, FadeIn, FadeOut, Mute;
        public string FadeColor = "black";
        public string TransIn = "";
        public double TransDur = 1;
        public List<string> Effects = new();

        public string Name => System.IO.Path.GetFileName(FilePath);
        public double Length => Math.Max(0.1, (Out - In).TotalSeconds / Speed);

        public Clip Copy() { var n = (Clip)MemberwiseClone(); n.Effects = new List<string>(Effects); return n; }
    }
}
