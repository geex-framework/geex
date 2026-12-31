namespace Geex.Extensions.Payments;

public class PaymentsPermission : AppPermission<PaymentsPermission>
{
    public PaymentsPermission(string value) : base($"{nameof(Payments)}_{value}") { }

    internal PaymentsPermission(string name, string value) : base(name, value) { }

    public static PaymentsPermission Query { get; } = new("query_payments");
    public static PaymentsPermission ProcessPayments { get; } = new("admin_processPayments");
    public static PaymentsPermission ProcessRefunds { get; } = new("admin_processRefunds");

    /// <summary>重新核实异常扣款并确认履约.</summary>
    public static PaymentsPermission ConfirmReview { get; } = new("mutation_confirmPaymentReview");
}
