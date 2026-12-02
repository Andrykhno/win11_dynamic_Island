namespace Win11DynamicIsland.Island;

/// <summary>
/// Пружина для превращений острова: ~0,4 с до покоя, лёгкий перелёт (ζ ≈ 0,7).
/// </summary>
internal sealed class Spring
{
    private readonly double _eps;

    public double Value;
    public double Velocity;
    public double Target;
    public double Stiffness = 200;
    public double Damping = 19.8;

    public Spring(double value, double eps = 0.02)
    {
        Value = Target = value;
        _eps = eps;
    }

    public bool AtRest => Math.Abs(Value - Target) < _eps && Math.Abs(Velocity) < _eps * 4;

    /// <summary>Шаг интегрирования. Возвращает true, если пружина ещё движется.</summary>
    public bool Step(double dt)
    {
        if (AtRest)
        {
            Value = Target;
            Velocity = 0;
            return false;
        }
        var a = -Stiffness * (Value - Target) - Damping * Velocity;
        Velocity += a * dt;
        Value += Velocity * dt;
        return true;
    }

    public void Snap()
    {
        Value = Target;
        Velocity = 0;
    }

    /// <summary>Сменить цель; true, если она заметно изменилась.</summary>
    public bool Aim(double target)
    {
        if (Math.Abs(Target - target) < _eps / 2) return false;
        Target = target;
        return true;
    }
}
