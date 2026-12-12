// Rasterize the DLL's indexed triangles at pixel centers. No extrapolation through transparent margins.
static class Sampling
{
    public static byte[] Map(float[] data, int[] indices, int size)
    {
        if (size < 8 || size > 2048) throw new ArgumentOutOfRangeException(nameof(size));
        var result = new float[2*size*size];
        Array.Fill(result,-1f);
        for (int t=0;t<indices.Length;t+=3)
        {
            int a=4*indices[t], b=4*indices[t+1], c=4*indices[t+2];
            float x0=data[a]*size-.5f, y0=data[a+1]*size-.5f;
            float x1=data[b]*size-.5f, y1=data[b+1]*size-.5f;
            float x2=data[c]*size-.5f, y2=data[c+1]*size-.5f;
            float dx1=x1-x0, dx2=x2-x0, dy1=y1-y0, dy2=y2-y0;
            float den=dx1*dy2-dx2*dy1;
            if (!float.IsFinite(den) || den<=0) throw new InvalidDataException("Inverted or collapsed face");
            int l=Math.Max(0,(int)MathF.Floor(Math.Min(x0,Math.Min(x1,x2))));
            int r=Math.Min(size-1,(int)MathF.Ceiling(Math.Max(x0,Math.Max(x1,x2))));
            int top=Math.Max(0,(int)MathF.Floor(Math.Min(y0,Math.Min(y1,y2))));
            int bottom=Math.Min(size-1,(int)MathF.Ceiling(Math.Max(y0,Math.Max(y1,y2))));
            for(int y=top;y<=bottom;y++)
            for(int x=l;x<=r;x++)
            {
                float u=((x-x0)*dy2-(y-y0)*dx2)/den;
                float v=((y-y0)*dx1-(x-x0)*dy1)/den;
                float w=1-u-v;
                if (u<-.00001f || v<-.00001f || w<-.00001f) continue;
                int i=2*(y*size+x);
                result[i]=data[a+2]*w+data[b+2]*u+data[c+2]*v;
                result[i+1]=data[a+3]*w+data[b+3]*u+data[c+3]*v;
            }
        }
        byte[] bytes=new byte[result.Length*4];
        Buffer.BlockCopy(result,0,bytes,0,bytes.Length);
        return bytes;
    }
}
