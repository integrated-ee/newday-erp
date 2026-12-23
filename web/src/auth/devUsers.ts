/** The seeded development users (I1). Dev sign-in and the mock API share this list. */
export const DEV_USERS: readonly { email: string; name: string; scopes: readonly string[] }[] = [
  { email: 'admin@dev', name: 'Admin (dev)', scopes: ['setup.admin', 'customer.write', 'sales.post', 'vendor.write', 'purchase.post', 'crm.write', 'payment.post', 'reporting.read', 'ledger.post', 'inventory.setup', 'production.order', 'production.post', 'production.close', 'cost.adjust', 'planning.setup', 'planning.propose', 'planning.approve', 'sales.order', 'reporting.admin', 'annual-report.file', 'approval.decide'] },
  { email: 'accountant@dev', name: 'Accountant (dev)', scopes: ['customer.write', 'sales.post', 'vendor.write', 'purchase.post', 'crm.write', 'payment.post', 'reporting.read', 'approval.decide'] },
];
