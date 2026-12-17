export function PaymentStatusBadge({ state }: { state: string }) {
  const normalized = state.toLowerCase();
  let variant = 'bg-secondary';

  switch (normalized) {
    case 'completed':
      variant = 'bg-success';
      break;
    case 'failed':
    case 'rejected':
      variant = 'bg-danger';
      break;
    case 'unknown':
      variant = 'bg-warning text-dark';
      break;
    case 'refunded':
      variant = 'bg-info text-dark';
      break;
    case 'initiated':
    case 'fundsheld':
    case 'senttobiller':
      variant = 'bg-primary';
      break;
    default:
      variant = 'bg-secondary';
  }

  return <span className={`badge ${variant}`}>{state}</span>;
}

export function PaymentStateGuidance({ state }: { state: string }) {
  const normalized = state.toLowerCase();

  if (normalized === 'unknown') {
    return (
      <div className="alert alert-warning mb-0 mt-2" role="alert">
        <strong>Outcome Uncertain (Unknown):</strong> Processing with the biller is uncertain and
        your funds remain safely held. <strong>Do not resubmit this payment.</strong> PayLink
        automatically re-queries the biller or resolves it during reconciliation. Use Refresh to
        check the latest state.
      </div>
    );
  }

  if (normalized === 'senttobiller' || normalized === 'fundsheld' || normalized === 'initiated') {
    return (
      <div className="alert alert-info mb-0 mt-2" role="alert">
        Payment is currently in progress (<strong>{state}</strong>). Funds are held until the
        biller confirms the outcome. Use Refresh to check for updates.
      </div>
    );
  }

  if (normalized === 'failed' || normalized === 'refunded') {
    return (
      <div className="alert alert-secondary mb-0 mt-2" role="alert">
        Payment did not succeed (<strong>{state}</strong>). Any held wallet funds have been released
        or refunded.
      </div>
    );
  }

  if (normalized === 'rejected') {
    return (
      <div className="alert alert-danger mb-0 mt-2" role="alert">
        Payment was rejected before biller dispatch (for example: insufficient funds, payment
        limits, blocked account, or velocity limit). No funds were deducted.
      </div>
    );
  }

  return null;
}
