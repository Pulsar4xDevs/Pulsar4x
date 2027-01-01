namespace Pulsar4X.Ships.Shapes
{
    /// <summary>
    /// What stands for tank and hold contents whose resource has no PartMat link of its own. Used by
    /// <see cref="MaterialTable.ContentsProfileOf"/>.
    /// </summary>
    public static class ContentsMaterials
    {
        /// <summary>PartMat of loose stored goods with no physics profile of their own (crates, ore, parts): no strength; the density is the cargo's own.</summary>
        public const string LooseGoods = "loose-goods";
    }
}
