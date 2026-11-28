import { useDashboardSummary } from "@/hooks/useDashboard";
import type { DateRange } from "@/hooks/useDashboard";
import type { CategoryReportView } from "@/lib/report-params";
import { formatCurrency } from "@/lib/format";
import { StatCard } from "./StatCard";

interface SummaryStatsProps {
  dateRange: DateRange;
  categoryView: CategoryReportView;
  className?: string;
}

export function SummaryStats({
  dateRange,
  categoryView,
  className,
}: SummaryStatsProps) {
  const { data, isLoading } = useDashboardSummary(dateRange, categoryView);

  return (
    <div className={`kpis ${className ?? ""}`}>
      <StatCard
        title="Total receipts"
        value={String(Number(data?.totalReceipts ?? 0))}
        loading={isLoading}
      />
      <StatCard
        title="Total spent"
        value={formatCurrency(Number(data?.totalSpent ?? 0))}
        loading={isLoading}
      />
      <StatCard
        title="Avg trip"
        value={formatCurrency(Number(data?.averageTripAmount ?? 0))}
        loading={isLoading}
      />
      <StatCard
        title="Top category"
        value={data?.mostUsedCategory?.name ?? "—"}
        subtitle={
          data?.mostUsedCategory?.count
            ? `${Number(data.mostUsedCategory.count)} purchases`
            : undefined
        }
        loading={isLoading}
      />
    </div>
  );
}
