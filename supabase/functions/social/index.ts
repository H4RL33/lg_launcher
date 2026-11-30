import { createSocialHandler } from "./handler.ts";

const configuration = {
    projectUrl: Deno.env.get("SUPABASE_URL"),
    serviceKey: Deno.env.get("SUPABASE_SERVICE_ROLE_KEY"),
    secretKeys: Deno.env.get("SUPABASE_SECRET_KEYS"),
    verifierKey: Deno.env.get("LOOSEY_UIN_HMAC_KEY")?.trim(),
    proofEnabled: Deno.env.get("LOOSEY_SOCIAL_POW") !== "off",
};

if (!configuration.projectUrl) console.warn("Loosey Accounts: project URL is missing.");
if (!configuration.serviceKey && !configuration.secretKeys) {
    console.warn("Loosey Accounts: server API credentials are missing.");
}
if (!configuration.verifierKey) {
    console.warn("Loosey Accounts: UIN verifier key is missing.");
} else if (!/^[a-f0-9]{64}$/i.test(configuration.verifierKey)) {
    console.warn("Loosey Accounts: UIN verifier key must be 64 hexadecimal characters.");
}

Deno.serve(createSocialHandler(configuration));
