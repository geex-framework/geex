namespace Geex.Extensions.Payments;

public class PaymentsPermission : AppPermission<PaymentsPermission>
{
    public PaymentsPermission(string value) : base($"{nameof(Payments)}_{value}") { }

    internal PaymentsPermission(string name, string value) : base(name, value) { }

    /// <summary>重新核实异常扣款并确认履约.</summary>
    public static PaymentsPermission ConfirmReview { get; } = new("mutation_confirmPaymentReview");
}
