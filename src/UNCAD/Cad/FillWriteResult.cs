namespace UNCAD.Cad
{
    /// <summary>本次 CAD 写入核对的块数与实际修改的属性数，供填图和线管命令共用。</summary>
    internal readonly struct FillWriteResult
    {
        public FillWriteResult(int blocks, int values)
        {
            Blocks = blocks;
            Values = values;
        }

        public int Blocks { get; }
        public int Values { get; }
        public static FillWriteResult Empty => new FillWriteResult(0, 0);
    }
}
