import { format, parseISO } from 'date-fns'
import { useNavigate } from '@tanstack/react-router'
import {
  Printer,
  Settings,
  AlertTriangle,
  Check,
  History,
  Lock,
} from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu'
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/components/ui/select'
import { useCalendarV2 } from '../contexts/calendar-context'
import { DateNavigatorV2 } from './DateNavigatorV2'
import { ViewTabsV2 } from './ViewTabsV2'
import { CalendarFiltersPopoverV2 } from './CalendarFiltersPopoverV2'
import type { ColorTaxonomyMode } from '../types'

export function CalendarHeaderV2() {
  const navigate = useNavigate()
  const {
    setSelectedDate,
    filters,
    setFilters,
    colorMode,
    setColorMode,
    use24HourFormat,
    toggleTimeFormat,
    conflictGroups,
    options,
  } = useCalendarV2()

  const today = new Date()
  const currentMonthAbbr = format(today, 'MMM').toUpperCase()
  const currentDayNumber = format(today, 'd')

  const handleGoToday = () => {
    setSelectedDate(new Date())
  }

  const handlePrint = () => {
    window.print()
  }

  const selectedResolution = options.resolutionOptions.find(
    (r) => r.id === filters.bacResolutionId,
  )

  const getProjectStateBadge = (res: (typeof options.resolutionOptions)[number]) => {
    switch (res.projectState) {
      case 'overdue':
        return {
          label: `Overdue (${res.overdueCount})`,
          className: 'bg-rose-50 text-rose-700 border-rose-200 dark:bg-rose-950/50 dark:text-rose-300 dark:border-rose-800',
        }
      case 'due-soon':
        return {
          label: 'Due Soon',
          className: 'bg-amber-50 text-amber-700 border-amber-200 dark:bg-amber-950/50 dark:text-amber-300 dark:border-amber-800',
        }
      case 'completed':
        return {
          label: 'Completed',
          className: 'bg-emerald-50 text-emerald-700 border-emerald-200 dark:bg-emerald-950/50 dark:text-emerald-300 dark:border-emerald-800',
        }
      default:
        return {
          label: 'Ongoing',
          className: 'bg-blue-50 text-blue-700 border-blue-200 dark:bg-blue-950/50 dark:text-blue-300 dark:border-blue-800',
        }
    }
  }

  const handleSelectResolution = (val: string) => {
    setFilters((prev) => ({
      ...prev,
      bacResolutionId: val === 'all' ? null : val,
    }))
    if (val !== 'all') {
      const target = options.resolutionOptions.find((r) => r.id === val)
      if (target?.nextRelevantDate) {
        try {
          setSelectedDate(parseISO(target.nextRelevantDate))
        } catch {
          // Keep current date if parsing fails
        }
      }
    }
  }

  return (
    <div className="flex flex-col gap-3 border-b bg-card/50 backdrop-blur-xs px-4 py-2.5 sm:flex-row sm:items-center sm:justify-between shadow-2xs select-none">
      {/* Left side: Today button + Date Navigator */}
      <div className="flex items-center gap-3">
        {/* Tear-off style Today button */}
        <Button
          variant="outline"
          onClick={handleGoToday}
          className="flex h-11 w-11 flex-col items-center justify-center p-0 rounded-xl border-border/80 shadow-2xs hover:border-primary/50 transition-all cursor-pointer group"
          title="Jump to Today"
        >
          <span className="w-full bg-primary/90 text-[9px] font-black text-primary-foreground py-0.5 rounded-t-[10px] text-center tracking-wider">
            {currentMonthAbbr}
          </span>
          <span className="text-sm font-extrabold text-foreground py-0.5 group-hover:scale-110 transition-transform">
            {currentDayNumber}
          </span>
        </Button>

        {/* Date Navigator */}
        <DateNavigatorV2 />
      </div>

      {/* Center / Right controls */}
      <div className="flex flex-wrap items-center gap-2 sm:gap-2.5">
        {/* Hard Conflicts warning chip */}
        {conflictGroups.length > 0 && (
          <div className="hidden lg:flex items-center gap-1.5 px-2.5 py-1 rounded-lg bg-rose-50 dark:bg-rose-950/40 border border-rose-200 dark:border-rose-800 text-rose-800 dark:text-rose-200 text-xs font-semibold animate-pulse">
            <AlertTriangle className="h-3.5 w-3.5 text-rose-600" />
            <span>{conflictGroups.length} Committee Conflict{conflictGroups.length > 1 ? 's' : ''}</span>
          </div>
        )}

        {/* Quick BAC Resolution Filter / Combobox */}
        <div className="w-64 sm:w-80">
          <Select
            value={filters.bacResolutionId ?? 'all'}
            onValueChange={handleSelectResolution}
          >
            <SelectTrigger className="h-9 text-xs rounded-lg border-border/60 bg-background gap-2">
              <div className="flex items-center justify-between gap-1.5 min-w-0 flex-1 overflow-hidden">
                {selectedResolution ? (
                  <>
                    <span className="truncate font-semibold text-foreground text-left">
                      {selectedResolution.number}
                    </span>
                    <Badge
                      variant="outline"
                      className={`shrink-0 text-[10px] px-1.5 py-0 leading-4 font-semibold ${getProjectStateBadge(selectedResolution).className}`}
                    >
                      {getProjectStateBadge(selectedResolution).label}
                    </Badge>
                  </>
                ) : (
                  <SelectValue placeholder="All Active Procurements" />
                )}
              </div>
            </SelectTrigger>
            <SelectContent className="w-[420px] max-w-[92vw] max-h-80">
              <SelectItem
                value="all"
                className="text-xs font-semibold py-2 pl-3 pr-9"
              >
                All Active Procurements ({options.resolutionOptions.length})
              </SelectItem>
              {options.resolutionOptions.map((res) => {
                const badge = getProjectStateBadge(res)
                return (
                  <SelectItem
                    key={res.id}
                    value={res.id}
                    className="py-2 pl-3 pr-9 [&>span:last-child]:w-full [&>span:last-child]:min-w-0 [&>span:last-child]:overflow-hidden"
                  >
                    <div className="flex flex-col gap-0.5 min-w-0 w-full pr-1">
                      <div className="flex items-center justify-between gap-2 min-w-0">
                        <div className="flex items-center gap-1.5 min-w-0">
                          <span className="font-semibold text-xs text-foreground truncate">
                            {res.number}
                          </span>
                          {res.isLocked && (
                            <Lock className="h-3 w-3 text-muted-foreground shrink-0" />
                          )}
                        </div>
                        <div className="flex items-center gap-1.5 shrink-0">
                          <span className="text-[10px] text-muted-foreground font-medium">
                            {res.completedCount}/{res.totalMilestones}
                          </span>
                          <Badge
                            variant="outline"
                            className={`text-[10px] px-1.5 py-0 leading-4 font-semibold ${badge.className}`}
                          >
                            {badge.label}
                          </Badge>
                        </div>
                      </div>
                      <span
                        className="text-[11px] text-muted-foreground truncate block"
                        title={res.title}
                      >
                        {res.title}
                      </span>
                    </div>
                  </SelectItem>
                )
              })}
            </SelectContent>
          </Select>
        </div>

        {/* Filter Popover */}
        <CalendarFiltersPopoverV2 />

        {/* View Tabs */}
        <ViewTabsV2 />

        {/* Print Button */}
        <Button
          variant="outline"
          size="icon"
          onClick={handlePrint}
          className="h-9 w-9 rounded-lg border-border/60 hover:bg-muted"
          title="Print Calendar View"
        >
          <Printer className="h-4 w-4 text-foreground" />
        </Button>

        {/* Switch to Legacy Calendar View */}
        <Button
          variant="outline"
          size="sm"
          onClick={() => navigate({ to: '/v2/bidding-master-calendar-legacy' })}
          className="h-9 px-2.5 text-xs font-semibold gap-1.5 border-border/70 hover:bg-muted text-muted-foreground hover:text-foreground cursor-pointer shadow-2xs"
          title="Switch to Legacy Calendar View"
        >
          <History className="h-3.5 w-3.5" />
          <span className="hidden md:inline">Classic Calendar <span className="font-normal text-muted-foreground italic">(Legacy)</span></span>
        </Button>

        {/* Settings Dropdown */}
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button
              variant="outline"
              size="icon"
              className="h-9 w-9 rounded-lg border-border/60 hover:bg-muted"
              title="Calendar Settings"
            >
              <Settings className="h-4 w-4 text-foreground" />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="w-56 rounded-xl p-2 shadow-xl">
            <DropdownMenuLabel className="text-xs font-bold text-muted-foreground">
              Color Taxonomy
            </DropdownMenuLabel>
            <DropdownMenuRadioGroup
              value={colorMode}
              onValueChange={(val) => setColorMode(val as ColorTaxonomyMode)}
            >
              <DropdownMenuRadioItem value="project" className="text-xs font-medium cursor-pointer">
                By BAC Project / Resolution
              </DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="mode" className="text-xs font-medium cursor-pointer">
                By Procurement Mode (PB, DA, DC, RFQ)
              </DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="category" className="text-xs font-medium cursor-pointer">
                By Procurement Category
              </DropdownMenuRadioItem>
              <DropdownMenuRadioItem value="status" className="text-xs font-medium cursor-pointer">
                By Milestone Urgency / Status
              </DropdownMenuRadioItem>
            </DropdownMenuRadioGroup>

            <DropdownMenuSeparator />

            <DropdownMenuLabel className="text-xs font-bold text-muted-foreground">
              Time Format
            </DropdownMenuLabel>
            <DropdownMenuItem
              onClick={toggleTimeFormat}
              className="text-xs font-medium justify-between cursor-pointer"
            >
              <span>24-Hour Military Format</span>
              {use24HourFormat && <Check className="h-3.5 w-3.5 text-primary" />}
            </DropdownMenuItem>

            <DropdownMenuSeparator />
            <DropdownMenuItem
              onClick={() => navigate({ to: '/v2/bidding-master-calendar-legacy' })}
              className="text-xs font-medium justify-between cursor-pointer text-muted-foreground hover:text-foreground"
            >
              <span>Switch to Classic Calendar <span className="font-normal text-muted-foreground italic">(Legacy)</span></span>
              <History className="h-3.5 w-3.5 text-muted-foreground" />
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </div>
    </div>
  )
}
