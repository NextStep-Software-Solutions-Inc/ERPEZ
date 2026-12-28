import { useEffect } from 'react'
import { useForm } from '@tanstack/react-form'
import { z } from 'zod'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import FieldInfo from '@/components/FieldInfo'

export const approveBacResolutionSchema = z.object({
  remarks: z.string().max(1000, 'Remarks must not exceed 1,000 characters.').optional(),
})

export type ApproveBacResolutionFormValues = {
  remarks?: string
  signedDocument?: File
}

interface ApproveBacResolutionFormProps {
  bacResolutionId: string
  onSubmit: (values: ApproveBacResolutionFormValues) => Promise<void> | void
  isLoading?: boolean
  onDirtyChange?: (isDirty: boolean) => void
  formId?: string
}

export function ApproveBacResolutionForm({
  bacResolutionId,
  onSubmit,
  isLoading = false,
  onDirtyChange,
  formId,
}: ApproveBacResolutionFormProps) {
  const form = useForm({
    defaultValues: {
      remarks: '',
    },
    validators: {
      onSubmit: ({ value }) => {
        const result = approveBacResolutionSchema.safeParse(value)
        if (result.success) return undefined
        return {
          fields: {
            remarks: result.error.issues[0]?.message ?? 'Invalid remarks.',
          },
        }
      },
    },
    onSubmit: async ({ value }) => {
      await onSubmit({
        remarks: value.remarks?.trim() || undefined,
      })
      onDirtyChange?.(false)
    },
  })

  useEffect(() => {
    onDirtyChange?.(form.state.isDirty)
  }, [form.state.isDirty, onDirtyChange])

  return (
    <form
      id={formId}
      data-resolution-id={bacResolutionId}
      onSubmit={(event) => {
        event.preventDefault()
        event.stopPropagation()
        void form.handleSubmit()
      }}
      className="space-y-4"
    >
      <form.Field name="remarks">
        {(field) => (
          <div className="grid gap-2">
            <Label htmlFor={field.name}>Approval Remarks (Optional)</Label>
            <Textarea
              id={field.name}
              value={field.state.value}
              onBlur={field.handleBlur}
              onChange={(event) => field.handleChange(event.target.value)}
              placeholder="Enter optional approval remarks for the audit log..."
              rows={3}
              disabled={isLoading}
            />
            <p className="text-xs text-muted-foreground">
              Approving this BAC Resolution will atomically freeze the resolved BAC signatories into an immutable snapshot.
            </p>
            {field.state.meta.errors.length > 0 && (
              <div className="text-sm text-destructive">
                <FieldInfo field={field} />
              </div>
            )}
          </div>
        )}
      </form.Field>
    </form>
  )
}
