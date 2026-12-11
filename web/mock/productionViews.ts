// The production views as the server registers them (generated from ManufacturingViews.All and InventoryViews'
// item.change-costing-method, drift-checked by ProductionWebContractTests.Issue535_mock_production_views_match_server_views).
import type { ViewDefinition } from "../src/views/viewDefinition.ts";
import views from "./productionViews.json" with { type: "json" };

export const PRODUCTION_VIEWS = views as unknown as ViewDefinition[];
