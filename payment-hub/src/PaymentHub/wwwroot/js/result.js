// Shared helpers for success.html and failed.html.
//
// Real use:  /payment/success?id=<payment GUID>   /payment/failed?id=<payment GUID>
// Preview:   /payment/success   /payment/failed?code=14   (no id = sample data, nothing is read from the database)

const params = new URLSearchParams(location.search);
const paymentId = params.get('id');
const isDemo = params.get('demo') === '1' || !paymentId;

const esc = v => String(v ?? '').replace(/[&<>"]/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
const money = n => Number(n).toLocaleString();
const fmtDate = iso => iso ? new Date(iso).toLocaleString() : '—';   // browser's local time
const sleep = ms => new Promise(r => setTimeout(r, ms));

// 0012345678 -> ******5678
const maskAccount = a => a && a.length > 4 ? '*'.repeat(a.length - 4) + a.slice(-4) : (a || '—');

const DEMO_MESSAGES = { '00': 'Approved', '51': 'Insufficient funds', '14': 'Invalid account',
                        '12': 'Invalid transaction', '41': 'Lost or blocked account' };

// What the customer is told when a payment fails.
// Hub-internal codes (H401, HKEY, ...) describe OUR configuration problems: customers only see a generic text.
function friendlyReason(code, bankMessage) {
  switch (code) {
    case '51': return 'The payer account has insufficient funds.';
    case '14': return 'The payer account could not be found.';
    case '12': return 'This transaction is not supported. Only MMK payments are accepted.';
    case '41': return 'The account is blocked or has been reported lost.';
  }
  const isInternal = !code || code.startsWith('H');
  return !isInternal && bankMessage
    ? bankMessage
    : 'We could not complete your payment. Please try again later or contact support.';
}

function demoPayment(status) {
  const code = params.get('code') || (status === 'SUCCESS' ? '00' : '51');
  const now = new Date().toISOString();
  return {
    id: 'demo', hubReference: 'PH20261217101530123456',
    bankReference: status === 'SUCCESS' ? 'BNK-20261217-a021bdee' : null,
    status, responseCode: code, responseMessage: DEMO_MESSAGES[code] || 'Declined',
    amount: 125000, currency: 'MMK', payerAccount: '0012345678', payeeAccount: '0087654321',
    createdAt: now, completedAt: now
  };
}

function showMessage(icon, cls, title, text) {
  document.getElementById('card').innerHTML =
    `<div class="icon ${cls}">${icon}</div><h1>${esc(title)}</h1><p class="reason">${esc(text)}</p>
     <div class="actions"><a class="primary" href="/">Back to payment page</a></div>`;
}

// expected = 'SUCCESS' or 'FAILED' (the page we are on); render(p) draws the receipt.
// A payment that belongs on the OTHER page is redirected there; unfinished payments are polled.
async function initResultPage(expected, render) {
  if (isDemo) {
    document.getElementById('demoBanner').hidden = false;
    render(demoPayment(expected));
    return;
  }

  for (let i = 0; i < 60; i++) {
    let res;
    try { res = await fetch(`/api/payments/${encodeURIComponent(paymentId)}`); }
    catch { return showMessage('!', 'wait', 'Connection problem', 'Cannot reach the server. Please reload this page.'); }

    if (res.status === 404) return showMessage('?', 'wait', 'Payment not found', 'Check the link, or start a new payment.');
    if (!res.ok) return showMessage('!', 'wait', 'Something went wrong', 'Please try again later.');

    const p = await res.json();
    if (p.status === expected) return render(p);
    if (p.status === 'SUCCESS') return location.replace('/payment/success?id=' + encodeURIComponent(paymentId));
    if (p.status === 'FAILED')  return location.replace('/payment/failed?id=' + encodeURIComponent(paymentId));

    // PENDING / UNKNOWN: the bank has not given a final answer yet
    showMessage('…', 'wait', 'Payment is still processing', `Reference ${p.hubReference}. This page updates automatically.`);
    await sleep(3000);
  }
  showMessage('…', 'wait', 'Still processing', 'This is taking longer than usual. Please check again later.');
}
