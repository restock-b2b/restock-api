// Restock load test (k6). Finds how many concurrent shoppers the API serves within its targets.
//
// setup() seeds a marketplace through the public API: one distributor with PRODUCTS priced and
// stocked products, and RETAILERS approved shops, each with a partnership and a delivery address.
// Then one scenario per load level runs in turn, each with a fixed number of shoppers (virtual
// users) for STEP_SECONDS. Every level has its own thresholds, so the summary shows directly
// which levels met the targets. See loadtest/README.md.
//
// MODE=shoppers (default)  browsing, cart and checkout traffic, levels in users
// MODE=logins              logins per second only; password hashing is the costly part of sign-in

import http from 'k6/http';
import { check, fail, sleep } from 'k6';
import exec from 'k6/execution';
import { Counter } from 'k6/metrics';

const env = (name, fallback) => __ENV[name] ?? fallback;
const API = `${env('BASE_URL', 'http://api:8080')}/api/v1`;
const MODE = env('MODE', 'shoppers');
const RETAILERS = Number(env('RETAILERS', MODE === 'logins' ? 1 : 200));
const PRODUCTS = Number(env('PRODUCTS', 200));
const LEVELS = env('LEVELS', MODE === 'logins' ? '2,4,8,16' : '100,200,400,600,800,1000').split(',').map(Number);
const STEP_SECONDS = Number(env('STEP_SECONDS', 120));
const THINK_SECONDS = Number(env('THINK_SECONDS', 3));   // mean pause between a shopper's actions
const P95_MS = Number(env('P95_MS', 500));
const ADMIN_EMAIL = env('ADMIN_EMAIL', 'loadtest-admin@restock.test');
const ADMIN_PASSWORD = env('ADMIN_PASSWORD', 'Load-Test-Admin-1');
const PASSWORD = 'Load-Test-Pass-1';
const WORDS = ['water', 'juice', 'coffee', 'tea', 'milk', 'bread', 'cheese', 'soap', 'rice', 'pasta'];

const checkoutConflicts = new Counter('checkout_conflicts');

// --------------------------------------------------------------------------------- scenarios
const GRACE_SECONDS = 10;
const scenarios = {};
const thresholds = {};
LEVELS.forEach((level, i) => {
    const name = MODE === 'logins' ? `logins_${level}_per_s` : `users_${level}`;
    const startTime = `${i * (STEP_SECONDS + GRACE_SECONDS)}s`;
    scenarios[name] = MODE === 'logins'
        ? {
            executor: 'constant-arrival-rate', exec: 'signIn', startTime,
            rate: level, timeUnit: '1s', duration: `${STEP_SECONDS}s`,
            preAllocatedVUs: level * 4, maxVUs: level * 20, gracefulStop: `${GRACE_SECONDS}s`,
        }
        : {
            executor: 'constant-vus', exec: 'shopper', startTime,
            vus: level, duration: `${STEP_SECONDS}s`, gracefulStop: `${GRACE_SECONDS}s`,
        };
    thresholds[`http_req_duration{scenario:${name}}`] = [`p(95)<${MODE === 'logins' ? 1000 : P95_MS}`];
    thresholds[`http_req_failed{scenario:${name}}`] = ['rate<0.01'];
    if (MODE === 'logins') thresholds[`dropped_iterations{scenario:${name}}`] = ['count<1'];
});
// Per-endpoint timings across all levels. The limit is never reached: a threshold is simply how
// k6 is told to show a tagged metric in the end-of-test summary.
const ENDPOINTS = MODE === 'logins' ? ['auth: login']
    : ['catalog: list', 'catalog: search', 'catalog: product', 'cart: add', 'cart: view', 'cart: checkout', 'orders: list'];
ENDPOINTS.forEach((name) => { thresholds[`http_req_duration{name:${name}}`] = ['max>=0']; });

export const options = {
    scenarios,
    thresholds,
    setupTimeout: '15m',
    summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

// ------------------------------------------------------------------------------------ helpers
const json = (token) => ({
    headers: Object.assign({ 'Content-Type': 'application/json' }, token ? { Authorization: `Bearer ${token}` } : {}),
});

function call(method, path, body, token, expected, name) {
    const params = json(token);
    params.tags = { name: name ?? path };
    const res = http.request(method, `${API}${path}`, body === null ? null : JSON.stringify(body), params);
    if (res.status !== expected) fail(`${method} ${path}: expected ${expected}, got ${res.status}\n${res.body}`);
    return res.body ? res.json() : null;
}

function login(email, password) {
    const body = call('POST', '/auth/login', { email, password }, null, 200, 'setup: login');
    return { token: body.accessToken, companyId: body.user.company.id };
}

function company(type, adminToken) {
    const email = `${type}-${uuid()}@load.test`;
    const registered = call('POST', '/auth/register', {
        legalName: `Load ${type} LLC`,
        taxId: String(10_000_000_000 + Math.floor(Math.random() * 89_999_999_999)),
        companyType: type, firstName: 'Load', lastName: 'Test', email, password: PASSWORD,
    }, null, 202, 'setup: register');
    call('POST', `/admin/companies/${registered.companyId}/approve`, null, adminToken, 200, 'setup: approve');
    return Object.assign({ email }, login(email, PASSWORD));
}

function uuid() {
    return 'xxxxxxxxxxxx4xxxyxxxxxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
        const r = Math.floor(Math.random() * 16);
        return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
    });
}

const pick = (items) => items[Math.floor(Math.random() * items.length)];
const think = () => sleep(THINK_SECONDS * (0.5 + Math.random()));   // uniform, mean THINK_SECONDS

// -------------------------------------------------------------------------------------- setup
export function setup() {
    const admin = login(ADMIN_EMAIL, ADMIN_PASSWORD).token;
    const category = call('POST', '/categories', { name: 'Load test', nameEn: 'Load test', slug: `load-${uuid()}` }, admin, 201);

    const distributor = company('distributor', admin);
    const warehouse = call('POST', '/warehouses', { name: 'Main depot', city: 'Tbilisi' }, distributor.token, 201);
    const rows = Array.from({ length: PRODUCTS }, (_, i) => ({
        sku: `LT-${String(i).padStart(5, '0')}`,
        name: `${WORDS[i % WORDS.length]} product ${i}`,
        nameEn: `${WORDS[i % WORDS.length]} product ${i}`,
        categoryId: category.id, unit: 'pcs', unitsPerCase: 12, minOrderQty: 12,
    }));
    const report = call('POST', '/products/import', rows, distributor.token, 200);
    if (report.created !== PRODUCTS) fail(`import created ${report.created} of ${PRODUCTS} products`);

    const productIds = [];
    for (let page = 1; productIds.length < PRODUCTS; page++) {
        const list = call('GET', `/products?page=${page}&pageSize=200`, null, distributor.token, 200);
        list.items.forEach((p) => productIds.push(p.id));
        if (list.items.length === 0) break;
    }

    const priceList = call('POST', '/price-lists', { name: 'Standard', isDefault: true }, distributor.token, 201);
    call('PUT', `/price-lists/${priceList.id}/items`,
        productIds.flatMap((productId) => [
            { productId, minQuantity: 1, unitPrice: 1.90 },
            { productId, minQuantity: 120, unitPrice: 1.80 },
        ]), distributor.token, 200);
    // Stock that a run can never exhaust: a 409 should mean contention, not an empty warehouse.
    productIds.forEach((id) => call('PUT', `/inventory/${warehouse.id}/${id}`,
        { quantityOnHand: 1_000_000_000, reorderLevel: 50 }, distributor.token, 200, 'setup: stock'));

    const retailers = [];
    for (let i = 0; i < RETAILERS; i++) {
        const shop = company('retailer', admin);
        const request = call('POST', '/partnerships', { distributorId: distributor.companyId }, shop.token, 201, 'setup: partnership');
        call('POST', `/partnerships/${request.id}/approve`,
            { creditLimit: 0, paymentTermDays: 0, discountPercent: 0 }, distributor.token, 200, 'setup: approve partnership');
        const address = call('POST', '/addresses',
            { label: 'Main shop', line1: 'Rustaveli Ave 1', city: 'Tbilisi', isDefault: true }, shop.token, 201, 'setup: address');
        retailers.push({ email: shop.email, token: shop.token, addressId: address.id });
    }
    console.log(`seeded ${productIds.length} products and ${retailers.length} retailers`);
    return { distributorId: distributor.companyId, productIds, retailers };
}

// ---------------------------------------------------------------------------------- workloads

/**
 * One visit of a shop's buyer: browses the catalog, opens a product, and on about half of the
 * visits adds to the cart; a third of those end in a checkout. Shoppers beyond RETAILERS share
 * accounts, like colleagues of one shop working at the same time.
 */
export function shopper(data) {
    // Shoppers arrive over the first few seconds of a level, not all in the same millisecond: a
    // simultaneous start would measure a burst of N cold requests that real traffic never sends.
    if (exec.vu.iterationInScenario === 0) sleep(Math.random() * THINK_SECONDS * 4);

    const shop = data.retailers[(exec.vu.idInTest - 1) % data.retailers.length];
    const params = (name, extra) => Object.assign(json(shop.token), { tags: { name } }, extra ?? {});
    const ok = (res, name, ...statuses) =>
        check(res, { [`${name}: ${statuses.join('/')}`]: (r) => statuses.includes(r.status) });
    const d = data.distributorId;

    ok(http.get(`${API}/catalog/products?distributorId=${d}&page=${1 + Math.floor(Math.random() * 5)}&pageSize=20`,
        params('catalog: list')), 'catalog: list', 200);
    think();

    ok(http.get(`${API}/catalog/products?q=${pick(WORDS)}&pageSize=20`, params('catalog: search')), 'catalog: search', 200);
    think();

    const productId = pick(data.productIds);
    ok(http.get(`${API}/catalog/products/${productId}`, params('catalog: product')), 'catalog: product', 200);
    think();

    if (Math.random() < 0.5) {
        ok(http.post(`${API}/carts/${d}/items`, JSON.stringify({ productId, quantity: 12 * (1 + Math.floor(Math.random() * 10)) }),
            params('cart: add')), 'cart: add', 200);
        think();

        ok(http.get(`${API}/carts/${d}`, params('cart: view')), 'cart: view', 200);
        think();

        if (Math.random() < 0.33) {
            // 409 is a legitimate answer when a colleague's checkout emptied the shared cart first.
            const res = http.post(`${API}/carts/${d}/checkout`, JSON.stringify({ deliveryAddressId: shop.addressId }),
                params('cart: checkout', {
                    headers: Object.assign(json(shop.token).headers, { 'Idempotency-Key': uuid() }),
                    responseCallback: http.expectedStatuses(201, 409),
                }));
            ok(res, 'cart: checkout', 201, 409);
            if (res.status === 409) checkoutConflicts.add(1);
            think();
        }
    }

    ok(http.get(`${API}/orders?role=buyer&pageSize=20`, params('orders: list')), 'orders: list', 200);
    think();
}

/** One sign-in with email and password. */
export function signIn(data) {
    const res = http.post(`${API}/auth/login`, JSON.stringify({ email: data.retailers[0].email, password: PASSWORD }),
        Object.assign(json(null), { tags: { name: 'auth: login' } }));
    check(res, { 'auth: login: 200': (r) => r.status === 200 });
}
