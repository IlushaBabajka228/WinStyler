namespace WinStyler.Core.Animation;

/// <summary>
/// Пружинная анимация, как в macOS/iOS: значение "догоняет" цель с инерцией,
/// без рывков, даже если цель меняется посреди движения.
/// </summary>
public static class Spring
{
    /// <param name="stiffness">Жёсткость: больше — быстрее.</param>
    /// <param name="damping">1 — без перелёта (критическое затухание), меньше 1 — с лёгким "отскоком".</param>
    public static void Step(ref double value, ref double velocity, double target, double dt,
        double stiffness = 500, double damping = 1)
    {
        if (dt <= 0) return;
        double c = 2 * Math.Sqrt(stiffness) * damping;

        // Мелкие шаги — стабильно при любой частоте кадров.
        int steps = Math.Max(1, (int)Math.Ceiling(dt / (1.0 / 240)));
        double h = dt / steps;
        for (int i = 0; i < steps; i++)
        {
            double accel = stiffness * (target - value) - c * velocity;
            velocity += accel * h;
            value += velocity * h;
        }

        if (Math.Abs(target - value) < 0.002 && Math.Abs(velocity) < 0.002)
        {
            value = target;
            velocity = 0;
        }
    }

    /// <summary>Плавное экспоненциальное приближение (для прозрачности и т.п.).</summary>
    public static double Approach(double value, double target, double dt, double speed = 14) =>
        value + (target - value) * (1 - Math.Exp(-speed * dt));
}
