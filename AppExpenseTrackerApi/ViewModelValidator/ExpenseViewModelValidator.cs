using FluentValidation;
using System.Text.RegularExpressions;

namespace AppExpenseTrackerApi.ViewModelValidator
{
    public class ExpenseViewModelValidator : AbstractValidator<ExpenseViewModel>
    {
        public ExpenseViewModelValidator()
        {
            RuleFor(x => x.Item)
               .NotEmpty()
               // Stricter repeating check: catch "aaaa"
               .Must(x => !string.IsNullOrEmpty(x) && !Regex.IsMatch(x, @"(.)\1{3,}"))
               .WithMessage("Item name contains too many repeating characters.")
               
               // Consecutive consonants check: catch gibberish like "chdbdnsndnn"
               .Must(x => !string.IsNullOrEmpty(x) && !Regex.IsMatch(x, @"(?i)[bcdfghjklmnpqrstvwxyz]{6,}"))
               .WithMessage("Item name appears to be gibberish.")
               
               .MaximumLength(30).WithMessage("Item name is too long.");

            RuleFor(x => x.Amount)
                .GreaterThan(1).WithMessage("Please enter a valid amount greater than ₹1.");

            RuleFor(x => x.RoomId)
                .GreaterThan(0).WithMessage("Invalid room selection.");

            RuleFor(x => x.Date)
                .NotEmpty().WithMessage("Date is required.")
                .Must(BeAValidDate).WithMessage("Expense date cannot be in the future.");
        }

        private bool BeAValidDate(DateTime date)
        {
            // Allow up to 10 minutes clock tolerance against Indian Standard Time
            return date <= DateTimeProvider.NowIST.AddMinutes(10);
        }
    }
}
