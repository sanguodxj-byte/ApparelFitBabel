using System;
using UnityEngine;
using V = System.Numerics.Vector2;

namespace UniversalApparelCrossFit;

// Bounded local/global ARAP on the rectangular lattice. Solve only on a mesh cache miss.
// The fitted contour provides soft positional constraints. The rest shape allows a
// uniform size change, but penalizes the shearing of motifs, plates and free hems.
internal static class ShapeRelaxation
{
    private static V Rotate(V r, V p) => new(r.X*p.X-r.Y*p.Y, r.X*p.Y+r.Y*p.X);
    private static float Cross(V a, V b) => a.X*b.Y-a.Y*b.X;

    public static void Apply(Vector3[] vertices, Vector2[] uv, int[] triangles, int cols,
        float w, float h, bool flip, DirSilhouette src, Garment garment,
        RegionFit local, float stiffness, float strength)
    {
        int n = vertices.Length;
        float sign = flip ? -1f : 1f;
        float flex = Math.Clamp(local.RegionStiffness, 0f, 3f) * strength;

        var rest = new V[n];
        var anchor = new V[n];
        var current = new V[n];
        var candidate = new V[n];
        var rotation = new V[n];
        var rigidity = new float[n];
        for (int i=0; i<n; i++)
        {
            rest[i] = new V(sign*w*uv[i].x, h*uv[i].y);
            current[i] = anchor[i] = new V(vertices[i].x, vertices[i].z);
            float f = (1-uv[i].y-src.YTop)/src.Height;
            src.Sample(f, out float center, out float half);
            float r = MathF.Abs(uv[i].x-center)/Math.Max(.035f,half);
            float free = garment.Loose ? Math.Clamp((f-.51f)*3,0,1) : 0;
            float sleeve = Math.Clamp((r-1)*2,0,1);
            float detail = r < .36f || f < .15f ? .22f : 0;
            rigidity[i] = flex*(.32f + .8f*free + .55f*sleeve + detail +
                1.3f*stiffness + (garment.Kind == "armor" ? .45f : 0));
        }
        // Uniform rest scale estimated from the torso, excluding transparent padding.
        int a = 6*cols+5, b = 20*cols+5;
        float sx = Math.Abs((current[a+10].X-current[a].X)/(rest[a+10].X-rest[a].X));
        float sy = Math.Abs((current[b].Y-current[a].Y)/(rest[b].Y-rest[a].Y));
        float scale = Math.Clamp(MathF.Sqrt(sx*sy), .38f, 2.6f);
        Span<int> nb = stackalloc int[4];
        for (int pass=0; flex>0 && pass<4; pass++)
        {
            for (int stage=0; stage<2; stage++)
            for (int i=0; i<n; i++)
            {
                int count = 0;
                if (i%cols != 0) nb[count++] = i-1;
                if (i%cols != cols-1) nb[count++] = i+1;
                if (i>=cols) nb[count++] = i-cols;
                if (i+cols<n) nb[count++] = i+cols;
                V sum = V.Zero;
                for (int k=0; k<count; k++)
                {
                    int j = nb[k];
                    V d = rest[i]-rest[j];
                    if (stage == 0)
                    {
                        V e = current[i]-current[j];
                        sum += new V(V.Dot(d,e),Cross(d,e))/Math.Max(1e-8f,d.LengthSquared());
                    }
                    else
                    {
                        sum += current[j] + Rotate((rotation[i]+rotation[j])*.5f,d)*scale;
                    }
                }
                if (stage == 0)
                    rotation[i] = sum.LengthSquared() < 1e-12f ? V.UnitX : V.Normalize(sum);
                else
                    candidate[i] = (anchor[i]+sum*(rigidity[i]/count))/(1+rigidity[i]);
            }

            // Backtrack instead of publishing inverted or collapsed elements.
            if (!TryStep(current,candidate,rest,triangles)) break;
        }
        if (local.HemArc > 0 && local.PelvisEnd < 1 && uv[0].y > 0)
        {
            // Lift the outer seam with its sampled UV on explicitly shortened garments.
            // The same orientation guard applies to this last adjustment.
            float hem = current[cols/2].Y;
            float width = Math.Max(.035f*w,Math.Abs(current[cols-4].X-current[3].X)*.34f);
            for (int i=0; i<n; i++)
            {
                float x = Math.Clamp((current[i].X-current[cols/2].X)/width,-1f,1f);
                float falloff = Math.Clamp(1-(current[i].Y-hem)/(.16f*h),0,1);
                candidate[i] = current[i] + V.UnitY * (h * Math.Clamp(local.HemArc,0,.04f)
                    * 1.6f * strength * x*x * falloff);
            }
            if (Valid(current,candidate,rest,triangles,1)) current = candidate;
        }
        // Reuse the ARAP scratch buffers; the final rule applies even if an old
        // local override turns off ARAP. Zero deformation bypasses both stages.
        PreserveAspect(current, rest, triangles, cols, w, h, strength, anchor, candidate, rotation,
            src, uv, sign);
        for (int i=0; i<n; i++) vertices[i] = new Vector3(current[i].X,0,current[i].Y);
    }

    // For an oriented triangle let J = [u v] map the original quad to the fitted
    // surface. The Cauchy-Riemann residual u + rot90(v) vanishes for any uniform
    // scale and rotation. It also detects shear when the two edge lengths match.
    private static V Perp(V p) => new(-p.Y,p.X);

    private static void PreserveAspect(V[] x, V[] rest, int[] tris, int cols, float w, float h,
        float strength, V[] fitted, V[] proposal, V[] descent, DirSilhouette src, Vector2[] uv, float sign)
    {
        int n=x.Length;
        // Keep a copy of the fitted outline. Large corrective steps must not pull
        // the fabric off the body, especially on a curved side profile.
        Span<V> original = stackalloc V[n];
        x.CopyTo(original);
        Span<V> limits = stackalloc V[n];
        for (int i=0;i<n;i++)
        {
            float f=(1-uv[i].y-src.YTop)/src.Height;
            src.Sample(f,out float center,out float half);
            float radius=sign*(uv[i].x-center)/Math.Max(.035f,half);
            float edge=Math.Clamp((Math.Abs(radius)-.5f)*2.5f,0,1) *
                Math.Clamp((1.7f-Math.Abs(radius))*2,0,1);
            float torso=Math.Clamp((1.08f-f)*5,0,1)*Math.Clamp((f+.1f)*7,0,1);
            limits[i]=new V(Math.Sign(radius)*edge*torso,
                Math.Clamp((.35f-f)*4,0,1)-Math.Clamp((f-.74f)*5,0,1));
        }
        // Bias the whole torso towards a similarity before local relaxation. A
        // uniform but anisotropic stretch has no interior smoothing gradient.
        V c=V.Zero, r=V.Zero;
        float sx=0;
        int mid=cols/2;
        for (int row=7;row<=19;row+=3)
        {
            int i=row*cols+mid;
            c+=x[i]; r+=rest[i];
            sx+=(x[i+5].X-x[i-5].X)/(rest[i+5].X-rest[i-5].X);
        }
        c*=.2f; r*=.2f; sx*=.2f;
        int bottom=6*cols+mid, top=20*cols+mid;
        float sy=(x[top].Y-x[bottom].Y)/(rest[top].Y-rest[bottom].Y);
        float uniform=MathF.Sqrt(Math.Max(.01f,sx*sy));
        for (int i=0;i<n;i++)
        {
            V delta=(c+uniform*(rest[i]-r)-x[i])*.22f;
            proposal[i]=x[i]+strength*V.Clamp(delta,new V(-.012f*w,-.008f*h),new V(.012f*w,.008f*h));
        }
        if (Valid(x,proposal,rest,tris,1)) Array.Copy(proposal,x,n);
        Array.Copy(x,fitted,n);
        Span<float> mass=stackalloc float[n];
        for (int pass=0;pass<7;pass++)
        {
            mass.Clear();
            Array.Clear(descent);
            for (int t=0;t<tris.Length;t+=3)
            {
                int i=tris[t], j=tris[t+1], k=tris[t+2];
                V a=rest[j]-rest[i], b=rest[k]-rest[i];
                V e=x[j]-x[i], f=x[k]-x[i];
                // Work with det(rest)*J. The relative error is scale independent.
                V u=b.Y*e-a.Y*f, v=a.X*f-b.X*e;
                V d=u+Perp(v);
                float relative=d.LengthSquared()/Math.Max(1e-18f,u.LengthSquared()+v.LengthSquared());
                float weight=(.22f+3*relative)/Math.Max(1e-10f,Math.Abs(Cross(a,b)));
                V q=Perp(d);
                V dj=weight*(b.Y*d+b.X*q), dk=-weight*(a.Y*d+a.X*q);
                descent[i]+=dj+dk;
                descent[j]-=dj;
                descent[k]-=dk;
                mass[i]+=weight*(b-a).LengthSquared();
                mass[j]+=weight*b.LengthSquared();
                mass[k]+=weight*a.LengthSquared();
            }
            for (int i=0;i<n;i++)
            {
                // Finite attachment to the solved fit keeps collars and hems
                // from drifting. Padding and free fabric can move further.
                float attachment=i%cols is >=4 and <=16 ? .76f : .25f;
                V delta=(descent[i]+attachment*(fitted[i]-x[i]))/(mass[i]+attachment);
                V next=x[i]+.62f*strength*delta;
                // Preserve coverage on the outline while the interior relaxes.
                // The remaining sweeps smooth the transition at these constraints.
                if (pass < 3)
                {
                    V shift=next-original[i];
                    if (shift.X*limits[i].X<0) next.X-=.45f*shift.X*Math.Abs(limits[i].X);
                    if (shift.Y*limits[i].Y<0) next.Y-=.45f*shift.Y*Math.Abs(limits[i].Y);
                }
                proposal[i]=next;
            }
            if (!TryStep(x,proposal,rest,tris)) break;
        }

        // Outliers can be virtually flat despite meeting the area test. Locally
        // project high-distortion triangles towards a similarity, then reconcile
        // shared vertices. |u+Rv| / |u-Rv| = (sigmaMax - sigmaMin)/(sigmaMax + sigmaMin).
        // A soft target of 2.5 allows a fitted contour where strict equality cannot.
        const float distortionLimit = (2.5f-1)/(2.5f+1);
        for (int pass=0;pass<3;pass++)
        {
            mass.Clear();
            Array.Clear(descent);
            bool any=false;
            for (int t=0;t<tris.Length;t+=3)
            {
                int i=tris[t], j=tris[t+1], k=tris[t+2];
                V a=rest[j]-rest[i], b=rest[k]-rest[i];
                V e=x[j]-x[i], f=x[k]-x[i];
                V u=b.Y*e-a.Y*f, rv=Perp(a.X*f-b.X*e);
                V d=u+rv;
                float sq=d.LengthSquared();
                float allowed=(u-rv).LengthSquared()*distortionLimit*distortionLimit;
                if (sq<=allowed || sq<1e-18f) continue;
                any=true;
                d*=(1-MathF.Sqrt(allowed/sq))/(a.LengthSquared()+b.LengthSquared()+(b-a).LengthSquared());
                V q=Perp(d);
                V dj=b.Y*d+b.X*q, dk=-(a.Y*d+a.X*q);
                descent[i]+=dj+dk;
                descent[j]-=dj;
                descent[k]-=dk;
                mass[i]++; mass[j]++; mass[k]++;
            }
            if (!any) break;
            for (int i=0;i<n;i++) proposal[i]=x[i]+strength*descent[i]/Math.Max(1,mass[i]);
            if (!TryStep(x,proposal,rest,tris)) break;
        }
    }

    private static bool TryStep(V[] current, V[] proposal, V[] rest, int[] tris)
    {
        for (float step=1;step>=1f/64;step*=.5f)
        {
            if (!Valid(current,proposal,rest,tris,step)) continue;
            for (int i=0;i<current.Length;i++) current[i]=V.Lerp(current[i],proposal[i],step);
            return true;
        }
        return false;
    }

    private static bool Valid(V[] x, V[] candidate, V[] rest, int[] tris, float step)
    {
        for (int t=0; t<tris.Length; t+=3)
        {
            int i=tris[t], j=tris[t+1], k=tris[t+2];
            V a = V.Lerp(x[i],candidate[i],step);
            V b = V.Lerp(x[j],candidate[j],step);
            V c = V.Lerp(x[k],candidate[k],step);
            float ratio = Cross(b-a,c-a)/Cross(rest[j]-rest[i],rest[k]-rest[i]);
            float before = Cross(x[j]-x[i],x[k]-x[i])/Cross(rest[j]-rest[i],rest[k]-rest[i]);
            if (!float.IsFinite(ratio) || ratio < Math.Min(.035f,.95f*before)) return false;
        }
        return true;
    }
}
