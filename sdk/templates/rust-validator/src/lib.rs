use newday_plugin_sdk::{Decimal, PluginHost, TypedError, ValidationResponse};
use serde::Deserialize;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct DepositInput {
    amount: String,
}

fn check_deposit(host: &impl PluginHost, input: &DepositInput) -> ValidationResponse {
    let _ctx = match host.context() {
        Ok(c) => c,
        Err(e) => return ValidationResponse::fail(vec![TypedError::new("my-validator.context", e)]),
    };
    let amount = match Decimal::parse(&input.amount) {
        Ok(d) => d,
        Err(_) => {
            return ValidationResponse::fail(vec![
                TypedError::new("my-validator.bad-amount", "Amount must be a valid decimal.")
                    .with_field("amount")
                    .with_rule("amount-decimal"),
            ]);
        }
    };
    let max = Decimal::parse("10000.00").unwrap();
    if amount.checked_round_half_away(2).map(|d| d.mantissa > max.mantissa).unwrap_or(true) {
        return ValidationResponse::fail(vec![
            TypedError::new("my-validator.too-large", "Amount exceeds partner limit of 10000.00.")
                .with_field("amount")
                .with_rule("partner-max-amount"),
        ]);
    }
    ValidationResponse::ok()
}

#[cfg(target_arch = "wasm32")]
#[extism_pdk::plugin_fn]
pub fn validate_deposit(raw: String) -> extism_pdk::FnResult<String> {
    let env: newday_plugin_sdk::CommandHookInput<DepositInput> = serde_json::from_str(&raw)?;
    let res = check_deposit(&newday_plugin_sdk::ExtismHost, &env.input);
    Ok(serde_json::to_string(&res)?)
}

#[cfg(test)]
mod tests {
    use super::*;
    use newday_plugin_sdk::testing::MockHost;

    #[test]
    fn allows_valid_amount_and_rejects_excess() {
        let host = MockHost::new("00000000-0000-0000-0000-0000000000c1");
        assert!(check_deposit(&host, &DepositInput { amount: "500.00".into() }).valid);

        let too_large = check_deposit(&host, &DepositInput { amount: "10000.01".into() });
        assert!(!too_large.valid);
        assert_eq!(too_large.errors[0].code, "my-validator.too-large");

        let bad = check_deposit(&host, &DepositInput { amount: "abc".into() });
        assert!(!bad.valid);
        assert_eq!(bad.errors[0].code, "my-validator.bad-amount");
    }
}
