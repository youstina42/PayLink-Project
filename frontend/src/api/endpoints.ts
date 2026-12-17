import { apiClient } from './client';
import type {
  AccessTokenResponse,
  AccountStatusResponse,
  AuditLogPageResponse,
  BillerDto,
  BillerServiceDto,
  BillInquiryResult,
  CreateAccessTokenRequest,
  CreateBillerRequest,
  CreateBillerServiceRequest,
  CreateBillInquiryRequest,
  CreateFeeRuleRequest,
  CreatePaymentApiRequest,
  CreatePromotionRequest,
  CreateRequiredFieldRequest,
  CurrentUserResponse,
  CustomerInformationResponse,
  CustomerListPageResponse,
  CustomerRegistrationResponse,
  DailyTotalsReportResponse,
  FeeQuoteResponse,
  FeeRuleResponse,
  ImportSettlementResult,
  NotificationResponse,
  PagedResult,
  PaymentApiResponse,
  PaymentHistoryPageResponse,
  PaymentLimitRuleResponse,
  PaymentResult,
  PaymentSubmitResponse,
  PromotionResponse,
  ReconciliationDifferenceDetailResponse,
  ReconciliationDifferenceResponse,
  ReconciliationReportResponse,
  ReconciliationReportSummaryResponse,
  RefundRequestPageResponse,
  RefundResponse,
  RegisterCustomerRequest,
  RequiredFieldDto,
  SimulatedCardTopUpResponse,
  UpdateBillerRequest,
  UpdateFeeRuleRequest,
  UpdatePaymentLimitRuleRequest,
  UpdatePromotionRequest,
  ValidateCustomerInputResponse,
  WalletBalanceResponse,
  WalletTransactionResponse,
} from './types';

// Auth
export async function login(request: CreateAccessTokenRequest): Promise<AccessTokenResponse> {
  const { data } = await apiClient.post<AccessTokenResponse>('/api/auth/token', request);
  return data;
}

export async function getCurrentUser(): Promise<CurrentUserResponse> {
  const { data } = await apiClient.get<CurrentUserResponse>('/api/auth/me');
  return data;
}

// Accounts & Wallet
export async function registerCustomer(
  request: RegisterCustomerRequest,
): Promise<CustomerRegistrationResponse> {
  const { data } = await apiClient.post<CustomerRegistrationResponse>(
    '/api/accounts/customers',
    request,
  );
  return data;
}

export async function getCustomer(customerId: string): Promise<CustomerInformationResponse> {
  const { data } = await apiClient.get<CustomerInformationResponse>(
    `/api/accounts/customers/${customerId}`,
  );
  return data;
}

export async function updateCustomerMobileNumber(
  customerId: string,
  mobileNumber: string,
): Promise<void> {
  await apiClient.put(`/api/accounts/customers/${customerId}/mobile-number`, { mobileNumber });
}

export async function updateCustomerEmailAddress(
  customerId: string,
  emailAddress: string | null,
): Promise<void> {
  await apiClient.put(`/api/accounts/customers/${customerId}/email-address`, { emailAddress });
}

export async function getWalletBalance(customerId: string): Promise<WalletBalanceResponse> {
  const { data } = await apiClient.get<WalletBalanceResponse>(
    `/api/accounts/customers/${customerId}/wallet`,
  );
  return data;
}

export async function getWalletTransactions(
  customerId: string,
): Promise<WalletTransactionResponse[]> {
  const { data } = await apiClient.get<WalletTransactionResponse[]>(
    `/api/accounts/customers/${customerId}/wallet/transactions`,
  );
  return data;
}

export async function simulatedCardTopUp(
  customerId: string,
  payload: { amount: number; currency: string; reason: string; operationId: string },
): Promise<SimulatedCardTopUpResponse> {
  const { data } = await apiClient.post<SimulatedCardTopUpResponse>(
    `/api/accounts/customers/${customerId}/simulated-card-top-ups`,
    payload,
  );
  return data;
}

export async function agentCashTopUp(
  customerId: string,
  payload: { amount: number; currency: string; reason: string; operationId: string },
): Promise<WalletTransactionResponse> {
  const { data } = await apiClient.post<WalletTransactionResponse>(
    `/api/accounts/customers/${customerId}/agent-cash-top-ups`,
    payload,
  );
  return data;
}

export async function listCustomersAdmin(params: {
  page?: number;
  pageSize?: number;
  search?: string;
  verificationLevel?: string;
}): Promise<CustomerListPageResponse> {
  const { data } = await apiClient.get<CustomerListPageResponse>('/api/admin/customers', {
    params,
  });
  return data;
}

export async function upgradeCustomerVerification(
  customerId: string,
  reason: string,
): Promise<CustomerInformationResponse> {
  const { data } = await apiClient.put<CustomerInformationResponse>(
    `/api/accounts/customers/${customerId}/verification`,
    { reason },
  );
  return data;
}

export async function blockCustomerAccount(
  customerId: string,
  reason: string,
  expiresAt?: string | null,
): Promise<AccountStatusResponse> {
  const { data } = await apiClient.post<AccountStatusResponse>(
    `/api/accounts/customers/${customerId}/block`,
    { reason, expiresAt: expiresAt || null },
  );
  return data;
}

export async function unblockCustomerAccount(
  customerId: string,
  reason: string,
): Promise<AccountStatusResponse> {
  const { data } = await apiClient.post<AccountStatusResponse>(
    `/api/accounts/customers/${customerId}/unblock`,
    { reason },
  );
  return data;
}

export async function requestRefund(
  customerId: string,
  paymentId: string,
  reason: string,
): Promise<RefundResponse> {
  const { data } = await apiClient.post<RefundResponse>(
    `/api/accounts/customers/${customerId}/refund-requests`,
    { paymentId, reason },
  );
  return data;
}

export async function getCustomerRefundRequests(
  customerId: string,
  params?: { page?: number; pageSize?: number; status?: string },
): Promise<RefundRequestPageResponse> {
  const { data } = await apiClient.get<RefundRequestPageResponse>(
    `/api/accounts/customers/${customerId}/refund-requests`,
    { params },
  );
  return data;
}

export async function getStaffRefundRequests(params?: {
  page?: number;
  pageSize?: number;
  status?: string;
}): Promise<RefundRequestPageResponse> {
  const { data } = await apiClient.get<RefundRequestPageResponse>(
    '/api/accounts/admin/refund-requests',
    { params },
  );
  return data;
}

export async function approveRefund(
  refundRequestId: string,
  reason: string,
): Promise<RefundResponse> {
  const { data } = await apiClient.post<RefundResponse>(
    `/api/accounts/admin/refund-requests/${refundRequestId}/approval`,
    { reason },
  );
  return data;
}

export async function rejectRefund(
  refundRequestId: string,
  reason: string,
): Promise<RefundResponse> {
  const { data } = await apiClient.post<RefundResponse>(
    `/api/accounts/admin/refund-requests/${refundRequestId}/rejection`,
    { reason },
  );
  return data;
}

export async function getAuditLogs(params?: {
  page?: number;
  pageSize?: number;
  actorId?: string;
  action?: string;
  entityType?: string;
  entityId?: string;
  fromUtc?: string;
  toUtc?: string;
}): Promise<AuditLogPageResponse> {
  const { data } = await apiClient.get<AuditLogPageResponse>('/api/admin/audit-logs', {
    params,
  });
  return data;
}

export async function getPaymentLimits(): Promise<PaymentLimitRuleResponse[]> {
  const { data } = await apiClient.get<PaymentLimitRuleResponse[]>(
    '/api/accounts/admin/payment-limits',
  );
  return data;
}

export async function updatePaymentLimit(
  verificationLevel: string,
  request: UpdatePaymentLimitRuleRequest,
): Promise<PaymentLimitRuleResponse> {
  const { data } = await apiClient.put<PaymentLimitRuleResponse>(
    `/api/accounts/admin/payment-limits/${encodeURIComponent(verificationLevel)}`,
    request,
  );
  return data;
}

// Biller Catalog
export async function getActiveBillers(): Promise<BillerDto[]> {
  const { data } = await apiClient.get<BillerDto[]>('/api/billers');
  return data;
}

export async function getAdminBillers(status?: string): Promise<BillerDto[]> {
  const { data } = await apiClient.get<BillerDto[]>('/api/admin/billers', {
    params: status ? { status } : undefined,
  });
  return data;
}

export async function createBiller(request: CreateBillerRequest): Promise<BillerDto> {
  const { data } = await apiClient.post<BillerDto>('/api/billers', request);
  return data;
}

export async function replaceBiller(id: string, request: UpdateBillerRequest): Promise<BillerDto> {
  const { data } = await apiClient.put<BillerDto>(`/api/billers/${id}`, request);
  return data;
}

export async function patchBiller(id: string, request: UpdateBillerRequest): Promise<BillerDto> {
  const { data } = await apiClient.patch<BillerDto>(`/api/billers/${id}`, request);
  return data;
}

export async function getBillerServices(billerId: string): Promise<BillerServiceDto[]> {
  const { data } = await apiClient.get<BillerServiceDto[]>(`/api/billers/${billerId}/services`);
  return data;
}

export async function createBillerService(
  billerId: string,
  request: CreateBillerServiceRequest,
): Promise<BillerServiceDto> {
  const { data } = await apiClient.post<BillerServiceDto>(
    `/api/billers/${billerId}/services`,
    request,
  );
  return data;
}

export async function updateBillerService(
  billerId: string,
  serviceId: string,
  request: CreateBillerServiceRequest,
): Promise<BillerServiceDto> {
  const { data } = await apiClient.put<BillerServiceDto>(
    `/api/billers/${billerId}/services/${serviceId}`,
    request,
  );
  return data;
}

export async function updateBillerServiceStatus(
  billerId: string,
  serviceId: string,
  status: string,
): Promise<BillerServiceDto> {
  const { data } = await apiClient.patch<BillerServiceDto>(
    `/api/billers/${billerId}/services/${serviceId}`,
    { status },
  );
  return data;
}

export async function getRequiredFields(
  billerId: string,
  serviceId: string,
): Promise<RequiredFieldDto[]> {
  const { data } = await apiClient.get<RequiredFieldDto[]>(
    `/api/billers/${billerId}/services/${serviceId}/required-fields`,
  );
  return data;
}

export async function createRequiredField(
  billerId: string,
  serviceId: string,
  request: CreateRequiredFieldRequest,
): Promise<RequiredFieldDto> {
  const { data } = await apiClient.post<RequiredFieldDto>(
    `/api/billers/${billerId}/services/${serviceId}/required-fields`,
    request,
  );
  return data;
}

export async function updateRequiredField(
  billerId: string,
  serviceId: string,
  fieldId: string,
  request: CreateRequiredFieldRequest,
): Promise<RequiredFieldDto> {
  const { data } = await apiClient.put<RequiredFieldDto>(
    `/api/billers/${billerId}/services/${serviceId}/required-fields/${fieldId}`,
    request,
  );
  return data;
}

export async function deleteRequiredField(
  billerId: string,
  serviceId: string,
  fieldId: string,
): Promise<void> {
  await apiClient.delete(
    `/api/billers/${billerId}/services/${serviceId}/required-fields/${fieldId}`,
  );
}

export async function validateCustomerInput(
  billerId: string,
  serviceId: string,
  customerInputs: Record<string, string>,
): Promise<ValidateCustomerInputResponse> {
  const { data } = await apiClient.post<ValidateCustomerInputResponse>(
    `/api/billers/${billerId}/services/${serviceId}/validate-input`,
    { customerInputs },
  );
  return data;
}

// Payments & Inquiries
export async function createBillInquiry(
  request: CreateBillInquiryRequest,
): Promise<BillInquiryResult> {
  const { data } = await apiClient.post<BillInquiryResult>('/api/payments/inquiries', request);
  return data;
}

export async function createPayment(
  request: CreatePaymentApiRequest,
): Promise<PaymentSubmitResponse> {
  const response = await apiClient.post<PaymentResult>('/api/payments', request);
  const replayHeader = String(response.headers['idempotent-replay'] ?? '').toLowerCase();
  return {
    payment: response.data,
    isReplay: replayHeader === 'true' || response.status === 200,
  };
}

export async function getPayments(params?: {
  page?: number;
  pageSize?: number;
  state?: string;
  fromUtc?: string;
  toUtc?: string;
  customerId?: string;
}): Promise<PaymentHistoryPageResponse> {
  const { data } = await apiClient.get<PaymentHistoryPageResponse>('/api/payments', { params });
  return data;
}

export async function getPaymentById(paymentId: string): Promise<PaymentApiResponse> {
  const { data } = await apiClient.get<PaymentApiResponse>(`/api/payments/${paymentId}`);
  return data;
}

export async function getPaymentByReference(reference: string): Promise<PaymentApiResponse> {
  const { data } = await apiClient.get<PaymentApiResponse>(
    `/api/payments/by-reference/${encodeURIComponent(reference)}`,
  );
  return data;
}

// Fees & Promotions
export async function calculateFeeQuote(
  serviceId: string,
  paymentAmount: number,
): Promise<FeeQuoteResponse> {
  const { data } = await apiClient.post<FeeQuoteResponse>('/api/fees/quotes', {
    serviceId,
    paymentAmount,
  });
  return data;
}

export async function getFeeRules(): Promise<FeeRuleResponse[]> {
  const { data } = await apiClient.get<FeeRuleResponse[]>('/api/admin/fees/rules');
  return data;
}

export async function createFeeRule(request: CreateFeeRuleRequest): Promise<FeeRuleResponse> {
  const { data } = await apiClient.post<FeeRuleResponse>('/api/admin/fees/rules', request);
  return data;
}

export async function updateFeeRule(
  feeRuleId: string,
  request: UpdateFeeRuleRequest,
): Promise<FeeRuleResponse> {
  const { data } = await apiClient.put<FeeRuleResponse>(
    `/api/admin/fees/rules/${feeRuleId}`,
    request,
  );
  return data;
}

export async function getPromotions(billerId?: string): Promise<PromotionResponse[]> {
  const { data } = await apiClient.get<PromotionResponse[]>('/api/admin/fees/promotions', {
    params: billerId ? { billerId } : undefined,
  });
  return data;
}

export async function createPromotion(
  request: CreatePromotionRequest,
): Promise<PromotionResponse> {
  const { data } = await apiClient.post<PromotionResponse>('/api/admin/fees/promotions', request);
  return data;
}

export async function updatePromotion(
  promotionId: string,
  request: UpdatePromotionRequest,
): Promise<PromotionResponse> {
  const { data } = await apiClient.put<PromotionResponse>(
    `/api/admin/fees/promotions/${promotionId}`,
    request,
  );
  return data;
}

// Notifications
export async function getCustomerNotifications(
  customerId: string,
): Promise<NotificationResponse[]> {
  const { data } = await apiClient.get<NotificationResponse[]>(
    `/api/notifications/customer/${customerId}`,
  );
  return data;
}

// Reconciliation
export async function uploadSettlementCsv(
  billerId: string,
  fileDate: string,
  csvContent: string,
): Promise<ImportSettlementResult> {
  const { data } = await apiClient.post<ImportSettlementResult>(
    '/api/reconciliation/settlement-files',
    csvContent,
    {
      params: { billerId, fileDate },
      headers: { 'Content-Type': 'text/csv' },
    },
  );
  return data;
}

export async function listReconciliationReports(params?: {
  billerId?: string;
  fromDate?: string;
  toDate?: string;
  hasDifferences?: boolean;
  page?: number;
  pageSize?: number;
}): Promise<PagedResult<ReconciliationReportSummaryResponse>> {
  const { data } = await apiClient.get<PagedResult<ReconciliationReportSummaryResponse>>(
    '/api/reconciliation/reports',
    { params },
  );
  return data;
}

export async function getReconciliationReport(
  reportId: string,
): Promise<ReconciliationReportResponse> {
  const { data } = await apiClient.get<ReconciliationReportResponse>(
    `/api/reconciliation/reports/${reportId}`,
  );
  return data;
}

export async function getOpenReconciliationDifferences(): Promise<
  ReconciliationDifferenceResponse[]
> {
  const { data } = await apiClient.get<ReconciliationDifferenceResponse[]>(
    '/api/reconciliation/differences/open',
  );
  return data;
}

export async function getReconciliationDifferenceDetail(
  differenceId: string,
): Promise<ReconciliationDifferenceDetailResponse> {
  const { data } = await apiClient.get<ReconciliationDifferenceDetailResponse>(
    `/api/reconciliation/differences/${differenceId}`,
  );
  return data;
}

export async function resolveReconciliationDifference(
  differenceId: string,
  reason: string,
  decision?: string,
): Promise<ReconciliationDifferenceDetailResponse> {
  const { data } = await apiClient.post<ReconciliationDifferenceDetailResponse>(
    `/api/reconciliation/differences/${differenceId}/resolve`,
    { reason, decision: decision || null },
  );
  return data;
}

// Reports
export async function getDailyTotalsReport(date: string): Promise<DailyTotalsReportResponse> {
  const { data } = await apiClient.get<DailyTotalsReportResponse>(
    '/api/admin/reports/daily-totals',
    { params: { date } },
  );
  return data;
}
