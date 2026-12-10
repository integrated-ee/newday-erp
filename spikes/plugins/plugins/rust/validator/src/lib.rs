//! Partner validator for sales.post-invoice, written against the Extism Rust PDK.
//!
//! JSON in (the command), JSON out (a typed validation result). The only way to read state is
//! the `read_party` host function, which the host records into the command's read set.
//! The same rules are implemented in ../../js/src/index.js; the .NET tests require both
//! plugins to return identical results for the same input.

use extism_pdk::*;
use serde::{Deserialize, Serialize};

#[host_fn]
extern "ExtismHost" {
    fn read_party(id: String) -> String;
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct SalesInvoice {
    customer_id: String,
    invoice_date: String,
    due_date: String,
    currency: String,
    lines: Vec<Line>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Line {
    quantity: f64,
    unit_price: f64,
    discount_pct: f64,
    amount: f64,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Party {
    found: bool,
    #[serde(default)]
    blocked: bool,
    #[serde(default)]
    currency: String,
    #[serde(default)]
    credit_limit: f64,
    #[serde(default)]
    balance: f64,
}

#[derive(Serialize)]
struct ValidationError {
    code: String,
    field: String,
    rule: String,
    suggestion: Option<String>,
}

#[derive(Serialize)]
struct ValidationResult {
    valid: bool,
    errors: Vec<ValidationError>,
}

fn err(code: &str, field: String, rule: String, suggestion: Option<&str>) -> ValidationError {
    ValidationError {
        code: code.to_string(),
        field,
        rule,
        suggestion: suggestion.map(|s| s.to_string()),
    }
}

/// Money arrives as JSON numbers (binary floats); the plugin converts to integer cents,
/// rounding halves away from zero, so sums of cents are exact. The conversion itself is not:
/// 1.005 * 100 is 100.4999..., so a unit price of 1.005 rounds to 1.00, not 1.01. That is
/// why partner plugin kits should receive money as strings or minor units.
fn cents(x: f64) -> i64 {
    (x * 100.0).round() as i64
}

fn fmt_eur(c: i64) -> String {
    let sign = if c < 0 { "-" } else { "" };
    format!("{}{}.{:02}", sign, (c / 100).abs(), (c % 100).abs())
}

#[plugin_fn]
pub fn validate(input: String) -> FnResult<String> {
    let inv: SalesInvoice = serde_json::from_str(&input)?;
    let mut errors = Vec::new();

    let party_json = unsafe { read_party(inv.customer_id.clone())? };
    let party: Party = serde_json::from_str(&party_json)?;

    if !party.found {
        errors.push(err(
            "PARTY_NOT_FOUND",
            "customerId".into(),
            format!("customer {} must exist", inv.customer_id),
            Some("party.create-customer"),
        ));
    } else {
        if party.blocked {
            errors.push(err(
                "PARTY_BLOCKED",
                "customerId".into(),
                format!("customer {} is blocked", inv.customer_id),
                Some("party.unblock-customer"),
            ));
        }
        if party.currency != inv.currency {
            errors.push(err(
                "CURRENCY_MISMATCH",
                "currency".into(),
                format!("invoice currency must be the customer currency {}", party.currency),
                None,
            ));
        }
    }

    if inv.due_date < inv.invoice_date {
        errors.push(err(
            "DUE_BEFORE_INVOICE",
            "dueDate".into(),
            "due date must not be before the invoice date".into(),
            None,
        ));
    }

    if inv.lines.is_empty() {
        errors.push(err("NO_LINES", "lines".into(), "an invoice needs at least one line".into(), None));
    }

    let mut total: i64 = 0;
    for (i, l) in inv.lines.iter().enumerate() {
        if l.quantity <= 0.0 {
            errors.push(err(
                "INVALID_QUANTITY",
                format!("lines[{}].quantity", i),
                "quantity must be positive".into(),
                None,
            ));
        }
        if l.unit_price < 0.0 {
            errors.push(err(
                "NEGATIVE_PRICE",
                format!("lines[{}].unitPrice", i),
                "unit price must not be negative".into(),
                None,
            ));
        }
        let gross = l.quantity * l.unit_price;
        let net = gross - gross * l.discount_pct / 100.0;
        let expected = cents(net);
        let actual = cents(l.amount);
        if expected != actual {
            errors.push(err(
                "AMOUNT_MISMATCH",
                format!("lines[{}].amount", i),
                format!("amount must be quantity x unit price less discount = {}", fmt_eur(expected)),
                None,
            ));
        }
        total += actual;
    }

    if party.found {
        let limit = cents(party.credit_limit);
        let used = cents(party.balance) + total;
        if used > limit {
            errors.push(err(
                "CREDIT_LIMIT_EXCEEDED",
                "lines".into(),
                format!("limit EUR {}, used EUR {}", fmt_eur(limit), fmt_eur(used)),
                Some("sales.request-credit-approval"),
            ));
        }
    }

    let result = ValidationResult { valid: errors.is_empty(), errors };
    Ok(serde_json::to_string(&result)?)
}

/// Does no work: measures the fixed cost of a call with the same 2 KB input.
#[plugin_fn]
pub fn noop(input: String) -> FnResult<String> {
    Ok(input.len().to_string())
}
