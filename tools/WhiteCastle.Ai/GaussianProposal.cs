namespace WhiteCastle.AiTools;

// Small Gaussian process with an RBF kernel. Normalize all inputs to [0,1].
static class GaussianProposal
{
    static double Kernel(double[] a,double[] b)
    {
        double distance=0;
        for (int i=0;i<a.Length;i++) distance+=(a[i]-b[i])*(a[i]-b[i]);
        return Math.Exp(-distance/(2*.32*.32));
    }

    public static double[] Next(IReadOnlyList<(double[] X,double Y)> observations,int dimensions,Random random)
    {
        int count=observations.Count;
        double[] Sample() => Enumerable.Range(0,dimensions).Select(_=>random.NextDouble()).ToArray();
        if (count < 2) return Sample();
        double average=observations.Average(sample=>sample.Y);
        double scale=Math.Max(.5,Math.Sqrt(observations.Average(sample=>Math.Pow(sample.Y-average,2))));
        double best=observations.Max(sample=>(sample.Y-average)/scale);
        var lower=new double[count,count];
        var normalized=new double[count];
        for (int i=0;i<count;i++)
        {
            normalized[i]=(observations[i].Y-average)/scale;
            for (int j=0;j<=i;j++)
            {
                double value=Kernel(observations[i].X,observations[j].X)+(i==j?.08:0);
                for (int k=0;k<j;k++) value-=lower[i,k]*lower[j,k];
                lower[i,j]=i==j?Math.Sqrt(value):value/lower[j,j];
            }
        }
        var y=Forward(lower,normalized);
        double[] proposal=null;
        double bestEi=double.NegativeInfinity;
        for (int sample=0;sample<384;sample++)
        {
            var candidate=Sample();
            var projected=Forward(lower,observations.Select(item=>Kernel(item.X,candidate)).ToArray());
            double mean=0,variance=1;
            for (int i=0;i<count;i++)
            {
                mean+=projected[i]*y[i];
                variance-=projected[i]*projected[i];
            }
            double sigma=Math.Sqrt(Math.Max(1e-9,variance));
            double improvement=mean-best-.02;
            double z=improvement/sigma;
            double pdf=Math.Exp(-z*z/2)/Math.Sqrt(2*Math.PI);
            double ei=improvement*NormalCdf(z)+sigma*pdf;
            if (ei > bestEi) { bestEi=ei; proposal=candidate; }
        }
        return proposal;
    }

    static double[] Forward(double[,] lower,double[] values)
    {
        var result=new double[values.Length];
        for (int i=0;i<result.Length;i++)
        {
            double value=values[i];
            for (int k=0;k<i;k++) value-=lower[i,k]*result[k];
            result[i]=value/lower[i,i];
        }
        return result;
    }

    static double NormalCdf(double x)
    {
        double a=1/(1+.2316419*Math.Abs(x));
        double tail=Math.Exp(-x*x/2)/Math.Sqrt(2*Math.PI)*a*
            (.319381530+a*(-.356563782+a*(1.781477937+a*(-1.821255978+a*1.330274429))));
        return x<0?tail:1-tail;
    }
}
