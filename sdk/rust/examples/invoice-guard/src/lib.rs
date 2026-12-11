//! Sample partner validator plugin written with `newday-plugin-sdk` (#35).
//!
//! Validates a command carrying string-encoded decimal `quantity`, `unitPrice` and `expectedTotal`
//! using exact decimal arithmetic (no floating-point drift on e.g. `1 * 1.005 -> 1.01`).

use extism_pdk::*;
use newday_plugin_sdk::{CommandHookInput, Decimal, TypedError, ValidationResponse};
use serde::Deserialize;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct AmountCheckCommand {
    quantity: String,
    unit_price: String,
    expected_total: String,
}

#[plugin_fn]
pub fn validate_exact_amount(input: String) -> FnResult<String> {
    let envelope: CommandHookInput<AmountCheckCommand> = serde_json::from_str(&input)?;
    let qty = Decimal::parse(&envelope.input.quantity).map_err(Error::msg)?;
    let price = Decimal::parse(&envelope.input.unit_price).map_err(Error::msg)?;
    let expected = Decimal::parse(&envelope.input.expected_total)
        .map_err(Error::msg)?
        .round_half_away(2);
    let computed = qty.mul(price).round_half_away(2);

    let mut errors = Vec::new();
    if computed != expected {
        errors.push(
            TypedError::new(
                "invoice-guard.amount-mismatch",
                format!(
                    "Expected total {} does not match {} x {} = {}.",
                    expected.to_canonical_string(),
                    envelope.input.quantity,
                    envelope.input.unit_price,
                    computed.to_canonical_string()
                ),
            )
            .with_field("expectedTotal")
            .with_rule("exact-decimal-total"),
        );
    }

    Ok(serde_json::to_string(&ValidationResponse::from_errors(errors))?)
}
