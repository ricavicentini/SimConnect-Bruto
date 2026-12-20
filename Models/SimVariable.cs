using static VariableUnit;

readonly record struct SimVariable(string Name, VariableUnit Unit)
{
    public string UnitName => Unit switch
    {
        Number => "Number",
        Radians => "Radians",
        Position => "Position",
        PercentOver100 => "Percent Over 100",
        Mask => "Mask",
        Bool => "Bool",
        Degrees => "Degrees",
        Feet => "Feet",
        FeetPerMinute => "ft/min",
        _ => throw new ArgumentOutOfRangeException(nameof(Unit), Unit, null)
    };
}
