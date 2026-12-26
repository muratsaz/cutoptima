export type CuttingMode = 'Roll1D' | 'Sheet2D';
export type StockStatus = 'Available' | 'Reserved' | 'Consumed';
export type OptimizationMode = 'MinWaste' | 'MinSetups' | 'Balanced';
export type CuttingJobStatus = 'Pending' | 'Running' | 'Completed' | 'Failed';
export type ProductionStatus = 'Draft' | 'Approved' | 'Executed';
export type StockReservationStatus = 'Reserved' | 'Consumed' | 'Released';
export type StockMovementType = 'Reserved' | 'Consumed' | 'RemnantCreated' | 'Released';
export type UserRole = 'Admin' | 'Planner' | 'Operator';

export type SolverOutcomeStatus =
  | 'Pending'
  | 'Optimal'
  | 'Feasible'
  | 'Partial'
  | 'Infeasible'
  | 'NoSolutionWithinTimeLimit'
  | 'NoSolutionFound'
  | 'Invalid'
  | 'TransportTimeout'
  | 'TransportUnavailable'
  | 'TransportError'
  | 'Cancelled';

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  errors?: Record<string, string[]>;
  jobId?: string;
  solverStatus?: string;
}

export interface UserProfile {
  id: string;
  username: string;
  email: string;
  fullName: string;
  role: UserRole;
}

export interface AuthResponse {
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  user: UserProfile;
}

export interface MaterialTypeDto {
  id: string;
  code: string;
  name: string;
  unitPrice: number;
  thicknessOrGrammage: number;
  unit: string;
  description?: string | null;
  createdAtUtc: string;
}

export interface MachineProfileDto {
  id: string;
  code: string;
  name: string;
  mode: CuttingMode;
  kerfMm: number;
  edgeTrimLeftMm: number;
  edgeTrimRightMm: number;
  maxKnives: number;
  edgeTrimsCountTowardMaxKnives: boolean;
  edgeTrim2DMm: number;
  minRemnantWidthMm: number;
  minRemnantHeightMm: number;
}

export interface StockItemDto {
  id: string;
  code: string;
  materialTypeId: string;
  materialTypeName: string;
  mode: CuttingMode;
  widthMm: number;
  heightMm: number | null;
  rollLengthM: number | null;
  quantity: number;
  unitCost: number;
  isRemnant: boolean;
  status: StockStatus;
  sourceCuttingJobId?: string | null;
  sourceStockItemId?: string | null;
}

export interface CreateStockItemRequest {
  code: string;
  materialTypeId: string;
  mode: CuttingMode;
  widthMm: number;
  heightMm: number | null;
  rollLengthM: number | null;
  quantity: number;
  unitCost: number;
  isRemnant: boolean;
  status?: StockStatus;
}

export interface UpdateStockItemRequest {
  widthMm: number;
  heightMm: number | null;
  rollLengthM: number | null;
  quantity: number;
  unitCost: number;
  isRemnant: boolean;
  status: StockStatus;
  sourceCuttingJobId?: string | null;
  sourceStockItemId?: string | null;
}

export interface OrderItemDto {
  id: string;
  label: string;
  widthMm: number;
  heightMm: number | null;
  requiredLengthM: number | null;
  quantity: number;
  allowRotation: boolean;
  priority: number;
}

export interface OrderDto {
  id: string;
  orderNumber: string;
  customerName: string;
  dueDateUtc: string;
  materialTypeId: string;
  materialTypeName: string;
  mode: CuttingMode;
  notes?: string | null;
  items: OrderItemDto[];
}

export interface CreateOrderItemRequest {
  label: string;
  widthMm: number;
  heightMm: number | null;
  requiredLengthM: number | null;
  quantity: number;
  allowRotation: boolean;
  priority: number;
}

export interface CreateOrderRequest {
  orderNumber: string;
  customerName: string;
  dueDateUtc: string;
  materialTypeId: string;
  mode: CuttingMode;
  notes?: string | null;
  items: CreateOrderItemRequest[];
}

export interface RunOptimizationRequest {
  machineProfileId: string;
  stockItemIds: string[];
  orderIds: string[];
  optimizationMode: OptimizationMode;
  maxSolveSeconds: number;
}

// 1D & 2D Layout JSON structures returned by backend CuttingPatternDto
export interface StripCut1D {
  order_item_id: string;
  label: string;
  width_mm: number;
  x_start_mm: number;
  x_end_mm: number;
}

export interface Remnant1D {
  width_mm: number;
  x_start_mm: number;
  x_end_mm: number;
  source_stock_id: string;
}

export interface Layout1D {
  strips: StripCut1D[];
  knife_positions_mm: number[];
  edge_trim_left_mm: number;
  edge_trim_right_mm: number;
  used_width_mm: number;
  kerf_loss_mm: number;
  reusable_remnant_width_mm: number;
  scrap_waste_mm: number;
}

export interface PlacedPiece2D {
  order_item_id: string;
  label: string;
  node_id: string;
  x_mm: number;
  y_mm: number;
  width_mm: number;
  height_mm: number;
  rotated: boolean;
}

export interface GuillotineCutStep {
  step_index: number;
  parent_node_id: string;
  axis: 'vertical' | 'horizontal';
  offset_mm: number;
  position_mm: number;
  kerf_mm: number;
  child_a_id: string;
  child_b_id: string | null;
  child_a_width_mm: number;
  child_a_height_mm: number;
  child_b_width_mm: number | null;
  child_b_height_mm: number | null;
}

export interface Remnant2D {
  node_id: string;
  x_mm: number;
  y_mm: number;
  width_mm: number;
  height_mm: number;
  area_mm2: number;
  source_stock_id: string;
}

export interface Layout2D {
  pieces: PlacedPiece2D[];
  used_area_mm2: number;
  reusable_remnant_area_mm2: number;
  scrap_waste_area_mm2: number;
}

export interface UnfulfilledOrder {
  order_item_id: string;
  requested_quantity: number;
  fulfilled_quantity: number;
  unfulfilled_quantity: number;
}

export interface CuttingPatternDto {
  id: string;
  patternIndex: number;
  stockItemId: string | null;
  stockCode: string;
  patternSignature: string;
  physicalSetupKey: string | null;
  repeatCount: number;
  stockWidthMm: number;
  stockHeightMm: number | null;
  stockLengthM: number | null;
  isRemnantStock: boolean;
  knivesUsed: number | null;
  wastePercent: number;
  efficiencyPercent: number;
  layout: Layout1D | Layout2D | Record<string, unknown>;
  cutSteps: GuillotineCutStep[];
  remnants: (Remnant1D | Remnant2D)[];
}

export interface StockReservationDto {
  id: string;
  stockItemId: string;
  stockCode: string;
  quantity: number;
  status: StockReservationStatus;
  reservedAtUtc: string;
  consumedAtUtc: string | null;
}

export interface StockMovementDto {
  id: string;
  stockItemId: string;
  stockCode: string;
  movementType: StockMovementType;
  quantity: number;
  sourceStockItemId: string | null;
  performedByUserId: string;
  notes: string;
  occurredAtUtc: string;
}

export interface CuttingJobDto {
  id: string;
  jobNumber: string;
  machineProfileId: string;
  machineProfileName: string;
  createdByUserId: string;
  mode: CuttingMode;
  optimizationMode: OptimizationMode;
  maxSolveSeconds: number;
  jobStatus: CuttingJobStatus;
  solverStatus: SolverOutcomeStatus;
  statusReason: string;
  timeLimitReached: boolean;
  selectedStrategy: string;
  objectivePriority: string;
  solveTimeMs: number;
  totalStockUsed: number;
  uniqueSetups: number | null;
  knifeChanges: number | null;
  totalScrapWaste: number;
  totalReusableRemnant: number;
  totalWastePercent: number;
  totalEfficiencyPercent: number;
  totalCost: number;
  baselineComparable: boolean;
  baselineIncomparableReason: string | null;
  baselineStockUsed: number;
  baselineWastePercent: number;
  wasteReductionPercent: number | null;
  baselineTotalCost: number;
  costSavings: number | null;
  costSavingsPercent: number | null;
  sanityCheckPassed: boolean;
  sanityCheckErrors: string[];
  requestPayload: Record<string, unknown>;
  baselineComparison: Record<string, unknown>;
  unfulfilledOrders: UnfulfilledOrder[];
  remnantsGenerated: (Remnant1D | Remnant2D)[];
  createdAtUtc: string;
  patterns: CuttingPatternDto[];
  productionStatus?: ProductionStatus;
  approvedByUserId?: string | null;
  approvedAtUtc?: string | null;
  executedByUserId?: string | null;
  executedAtUtc?: string | null;
  reservations?: StockReservationDto[];
  stockMovements?: StockMovementDto[];
}
