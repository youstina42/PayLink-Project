// Exact TypeScript models mirroring PayLink.Api JSON contracts (camelCase).

export type UserRole = 'Customer' | 'Agent' | 'Support' | 'SupportEmployee' | 'Admin';

export interface AccessTokenResponse {
  accessToken: string;
  tokenType: string;
  userId: string;
  role: UserRole | string;
  expiresAtUtc: string;
}

export interface CurrentUserResponse {
  userId: string;
  name: string;
  role: UserRole | string;
  mobileNumber: string | null;
  emailAddress: string | null;
}

export interface CreateAccessTokenRequest {
  userId?: string;
  emailAddress?: string;
  mobileNumber?: string;
  password: string;
}

// Accounts & Wallet
export interface RegisterCustomerRequest {
  name: string;
  password: string;
  currency: string;
  registrationOperationId: string;
  mobileNumber: string;
  emailAddress?: string | null;
}

export interface CustomerRegistrationResponse {
  customerId: string;
  accountId: string;
  walletId: string;
  verificationLevel: string;
}

export interface CustomerInformationResponse {
  customerId: string;
  name: string;
  verificationLevel: string;
  isBlocked: boolean;
  registeredAt: string;
  mobileNumber: string | null;
  emailAddress: string | null;
}

export interface CustomerListPageResponse {
  page: number;
  pageSize: number;
  totalCount: number;
  items: CustomerInformationResponse[];
}

export interface AccountStatusResponse {
  accountId: string;
  customerId: string;
  isBlocked: boolean;
}

export interface WalletBalanceResponse {
  walletId: string;
  availableBalance: number;
  heldBalance: number;
  currency: string;
}

export interface WalletTransactionResponse {
  id: string;
  walletId: string;
  type: string;
  amount: number;
  currency: string;
  reason: string;
  createdAt: string;
  paymentId: string | null;
  holdId: string | null;
  operationId: string | null;
}

export interface SimulatedCardTopUpResponse {
  transaction: WalletTransactionResponse;
  isSimulated: boolean;
  notice: string;
}

export interface RefundResponse {
  refundRequestId: string;
  paymentId: string;
  amount: number;
  status: string;
  requestedBy: string;
  approvedBy: string | null;
  decidedBy: string | null;
  decidedAt: string | null;
  reason: string;
}

export interface RefundRequestPageResponse {
  page: number;
  pageSize: number;
  totalCount: number;
  items: RefundResponse[];
}

export interface AuditLogResponse {
  id: string;
  actorUserId: string;
  actorName: string;
  at: string;
  action: string;
  entityType: string;
  entityId: string;
  reason: string;
}

export interface AuditLogPageResponse {
  page: number;
  pageSize: number;
  totalCount: number;
  items: AuditLogResponse[];
}

export interface PaymentLimitRuleResponse {
  id: string;
  verificationLevel: string;
  minPayment: number;
  maxPayment: number;
  dailyLimit: number;
}

export interface UpdatePaymentLimitRuleRequest {
  minPayment: number;
  maxPayment: number;
  dailyLimit: number;
  reason: string;
}

// Biller Catalog
export interface BillerDto {
  id: string;
  code: string;
  name: string;
  serviceType: string;
  protocol: string;
  status: string;
  adapterKey: string;
}

export interface BillerServiceDto {
  id: string;
  billerId: string;
  name: string;
  minAmount: number;
  maxAmount: number;
  status: string;
}

export interface RequiredFieldDto {
  id: string;
  serviceId: string;
  label: string;
  type: string;
  validationRule: string;
}

export interface CreateBillerRequest {
  code: string;
  name: string;
  serviceType: string;
  protocol: string;
  status: string;
  adapterKey: string;
  services?: CreateBillerServiceRequest[];
}

export interface UpdateBillerRequest {
  code?: string;
  name?: string;
  serviceType?: string;
  protocol?: string;
  status?: string;
  adapterKey?: string;
}

export interface CreateBillerServiceRequest {
  name: string;
  minAmount: number;
  maxAmount: number;
}

export interface CreateRequiredFieldRequest {
  label: string;
  type: string;
  validationRule: string;
}

export interface ValidateCustomerInputResponse {
  valid: boolean;
  message?: string;
  errors?: string[];
}

// Payments & Inquiries
export interface CreateBillInquiryRequest {
  customerId: string;
  serviceId: string;
  inputs: Record<string, string>;
}

export interface BillInquiryResult {
  inquiryId: string;
  customerId: string;
  serviceId: string;
  amountDue: number;
  fee: number;
  total: number;
  currency: string;
  providerReference: string | null;
  createdAtUtc: string;
  expiresAtUtc: string;
}

export interface CreatePaymentApiRequest {
  customerId?: string | null;
  serviceId: string;
  amount: number;
  idempotencyKey: string;
  inquiryId?: string | null;
  inputs?: Record<string, string> | null;
}

export interface PaymentResult {
  paymentId: string;
  reference: string;
  state: string;
  amount: number;
  fee: number;
  total: number;
}

export interface PaymentSubmitResponse {
  payment: PaymentResult;
  isReplay: boolean;
}

export interface PaymentHistoryItem {
  fromState: string;
  toState: string;
  atUtc: string;
  billerResponse: string | null;
  errorCode: string | null;
}

export interface PaymentLedgerItem {
  type: string;
  amount: number;
  currency: string;
  reason: string;
  atUtc: string;
}

export interface PaymentApiResponse {
  paymentId: string;
  reference: string;
  customerId: string;
  agentId: string | null;
  serviceId: string;
  inquiryId: string | null;
  amount: number;
  fee: number;
  total: number;
  state: string;
  providerReference: string | null;
  createdAtUtc: string;
  updatedAtUtc: string;
  history: PaymentHistoryItem[];
  ledger: PaymentLedgerItem[];
}

export interface PaymentHistoryPageResponse {
  page: number;
  pageSize: number;
  totalCount: number;
  items: PaymentApiResponse[];
}

// Fees & Promotions
export interface FeeQuoteResponse {
  serviceId: string;
  paymentAmount: number;
  fee: number;
  currency: string;
  feeRuleId: string;
  promotionId: string | null;
  quotedAtUtc: string;
}

export interface FeeRuleResponse {
  feeRuleId: string;
  serviceId: string;
  type: string;
  value: number;
  minimumFee: number;
  tiers: string;
}

export interface CreateFeeRuleRequest {
  serviceId: string;
  type: string;
  value: number;
  minimumFee: number;
  tiers: string;
  reason: string;
}

export interface UpdateFeeRuleRequest {
  type: string;
  value: number;
  minimumFee: number;
  tiers: string;
  reason: string;
}

export interface PromotionResponse {
  promotionId: string;
  billerId: string;
  startDate: string;
  endDate: string;
}

export interface CreatePromotionRequest {
  billerId: string;
  startDate: string;
  endDate: string;
  reason: string;
}

export interface UpdatePromotionRequest {
  startDate: string;
  endDate: string;
  reason: string;
}

// Notifications
export interface NotificationResponse {
  id: string;
  paymentId: string;
  customerId: string;
  channel: string;
  recipient: string;
  message: string;
  retryCount: number;
  status: string;
  createdAt: string;
  deliveredAt: string | null;
  lastError: string | null;
}

// Reconciliation
export interface ImportSettlementResult {
  settlementFileId: string;
  reportId: string;
  totalRecords: number;
  matchedRecords: number;
  differenceCount: number;
  isDuplicateReplay: boolean;
  revisionNumber: number;
  resolvedUnknownCount: number;
  reconciliationProcessed: boolean;
  processingComplete: boolean;
}

export interface ReconciliationDifferenceResponse {
  id: string;
  paymentId: string | null;
  reference: string;
  differenceType: string;
  settlementStatus: string;
  payLinkStatus: string;
  settlementAmount: number | null;
  payLinkAmount: number | null;
  details: string;
  resolved: boolean;
  resolvedByUserId: string | null;
  resolvedAt: string | null;
  resolutionDecision: string | null;
  resolutionReason: string | null;
}

export interface ReconciliationDifferenceDetailResponse extends ReconciliationDifferenceResponse {
  reportId: string;
  settlementFileId: string;
  billerId: string;
  reportDate: string;
  evidenceJson: string | null;
}

export interface ReconciliationReportSummaryResponse {
  id: string;
  settlementFileId: string;
  billerId: string;
  billerCode: string;
  billerName: string;
  reportDate: string;
  generatedAt: string;
  revisionNumber: number;
  isAuthoritativeFinal: boolean;
  totalSettlementRecords: number;
  matchedRecords: number;
  resolvedUnknownCount: number;
  differenceCount: number;
  openDifferenceCount: number;
  noDifferences: boolean;
  isProcessed: boolean;
}

export interface ReconciliationReportResponse {
  id: string;
  settlementFileId: string;
  reportDate: string;
  generatedAt: string;
  totalSettlementRecords: number;
  matchedRecords: number;
  differenceCount: number;
  noDifferences: boolean;
  differences: ReconciliationDifferenceResponse[];
  billerId: string | null;
  revisionNumber: number;
  isAuthoritativeFinal: boolean;
  resolvedUnknownCount: number;
  isProcessed: boolean;
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

// Reports
export interface BillerFailureTotal {
  billerCode: string;
  billerName: string;
  count: number;
}

export interface DailyTotalsReportResponse {
  date: string;
  totalPayments: number;
  successfulPayments: number;
  failedPayments: number;
  totalEarnedServiceFees: number;
  totalCommissionsPaid: number;
  failuresByBiller: BillerFailureTotal[];
}
