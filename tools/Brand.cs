using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Collections.Generic;

class Brand {
    static byte[] Icon(int size) {
        using(var bmp=new Bitmap(size,size))
        using(var g=Graphics.FromImage(bmp))
        using(var file=new MemoryStream()){
            g.Clear(Color.FromArgb(16,27,41));
            int[] heights={5,9,7,12};
            string[] colors={"#4CDECC","#5AF0CF","#C3A3FF","#FFB453"};
            for(int i=0;i<4;i++){
                int left=(int)Math.Round(size*(2.5+3*i)/16), right=(int)Math.Round(size*(4.5+3*i)/16);
                int bottom=(int)Math.Round(size*14.0/16), top=(int)Math.Round(size*(14-heights[i])/16.0);
                using(var brush=new SolidBrush(ColorTranslator.FromHtml(colors[i]))){
                    int unit=Math.Max(1,size/16);
                    g.FillRectangle(brush,left,top,right-left,unit);
                    g.FillRectangle(brush,left,top+2*unit,right-left,bottom-top-2*unit);
                }
            }
            bmp.Save(file,ImageFormat.Png);
            return file.ToArray();
        }
    }
    static void Main(string[] args){
        string path=args[0];
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path,"Tile.png"),Icon(150));
        File.WriteAllBytes(Path.Combine(path,"Icon.png"),Icon(44));
        File.WriteAllBytes(Path.Combine(path,"StoreLogo.png"),Icon(50));
        File.WriteAllBytes(Path.Combine(path,"Listing.png"),Icon(1080));
        int[] sizes={16,24,32,48,64,128,256};
        using(var writer=new BinaryWriter(File.Create(Path.Combine(path,"CpuWatch.ico")))){
            writer.Write((short)0);writer.Write((short)1);writer.Write((short)sizes.Length);
            int offset=6+16*sizes.Length;
            var images=new List<byte[]>();
            foreach(int size in sizes){
                byte[] data=Icon(size);
                images.Add(data);
                writer.Write((byte)size);writer.Write((byte)size);writer.Write((short)0);
                writer.Write((short)1);writer.Write((short)32);writer.Write(data.Length);writer.Write(offset);
                offset+=data.Length;
            }
            foreach(var data in images)writer.Write(data);
        }
    }
}
