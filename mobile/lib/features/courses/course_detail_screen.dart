import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/providers.dart';
import '../../core/utils/formatters.dart';
import '../../core/utils/media_url.dart';
import '../../core/widgets/async_state_view.dart';
import '../../core/widgets/remote_image.dart';
import '../../core/widgets/section_header.dart';
import '../../models/course_models.dart';

final courseDetailProvider = FutureProvider.family<CourseDetail, int>((
  ref,
  courseId,
) {
  return ref.watch(homeRepositoryProvider).fetchCourse(courseId);
});

class CourseDetailScreen extends ConsumerWidget {
  const CourseDetailScreen({super.key, required this.courseId});

  final int courseId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final detail = ref.watch(courseDetailProvider(courseId));
    return Scaffold(
      appBar: AppBar(title: const Text('تفاصيل الدورة')),
      body: AsyncStateView<CourseDetail>(
        value: detail,
        onRetry: () async => ref.invalidate(courseDetailProvider(courseId)),
        builder: (data) => _DetailContent(detail: data),
      ),
    );
  }
}

class _DetailContent extends StatelessWidget {
  const _DetailContent({required this.detail});

  final CourseDetail detail;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final course = detail.card;

    return ListView(
      padding: const EdgeInsets.only(bottom: 28),
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 16, 16, 0),
          child: RemoteImage(
            url: resolveMediaUrl(course.imageUrl),
            height: 190,
            width: double.infinity,
            borderRadius: BorderRadius.circular(18),
          ),
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 14, 16, 0),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              if (course.categoryName != null)
                Text(
                  course.categoryName!,
                  style: theme.textTheme.labelMedium?.copyWith(
                    color: theme.colorScheme.primary,
                    fontWeight: FontWeight.w700,
                  ),
                ),
              const SizedBox(height: 4),
              Text(
                course.title,
                style: theme.textTheme.headlineSmall?.copyWith(
                  fontWeight: FontWeight.w800,
                  height: 1.3,
                ),
              ),
              if (course.titleEnglish != null) ...[
                const SizedBox(height: 4),
                Text(
                  course.titleEnglish!,
                  style: theme.textTheme.bodySmall?.copyWith(
                    color: const Color(0xFF64748B),
                  ),
                ),
              ],
              const SizedBox(height: 12),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  Chip(
                    label: Text(courseStatusLabel(course.status)),
                    avatar: const Icon(Icons.info_outline_rounded, size: 16),
                  ),
                  Chip(
                    label: Text(course.seatsLabel),
                    avatar: const Icon(Icons.event_seat_outlined, size: 16),
                  ),
                  if (course.durationText != null)
                    Chip(
                      label: Text(course.durationText!),
                      avatar: const Icon(Icons.timelapse_rounded, size: 16),
                    ),
                ],
              ),
              const SizedBox(height: 14),
              Row(
                children: [
                  Text(
                    course.priceLabel,
                    style: theme.textTheme.headlineSmall?.copyWith(
                      color: theme.colorScheme.primary,
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                  const Spacer(),
                  if (course.nextStartDate != null)
                    Text(
                      'تبدأ ${Formatters.shortDate(course.nextStartDate)}',
                      style: theme.textTheme.bodySmall?.copyWith(
                        color: const Color(0xFF64748B),
                      ),
                    ),
                ],
              ),
              if (course.location != null) ...[
                const SizedBox(height: 8),
                Row(
                  children: [
                    const Icon(
                      Icons.place_outlined,
                      size: 16,
                      color: Color(0xFF64748B),
                    ),
                    const SizedBox(width: 4),
                    Text(
                      course.location!,
                      style: theme.textTheme.bodySmall?.copyWith(
                        color: const Color(0xFF64748B),
                      ),
                    ),
                  ],
                ),
              ],
              if (course.instructorNames.isNotEmpty) ...[
                const SizedBox(height: 8),
                Text(
                  'المدربون: ${course.instructorNames.join('، ')}',
                  style: theme.textTheme.bodySmall?.copyWith(
                    color: const Color(0xFF475569),
                  ),
                ),
              ],
              if (course.summary != null) ...[
                const SizedBox(height: 14),
                Text(
                  course.summary!,
                  style: theme.textTheme.bodyMedium?.copyWith(height: 1.6),
                ),
              ],
            ],
          ),
        ),
        if (detail.description != null)
          _TextSection(title: 'وصف الدورة', body: detail.description!),
        if (detail.objectives != null)
          _TextSection(title: 'أهداف الدورة', body: detail.objectives!),
        if (detail.content != null)
          _TextSection(title: 'محتوى الدورة', body: detail.content!),
        if (detail.certificateFee != null) ...[
          const SectionHeader(title: 'رسوم الشهادة'),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Card(
              child: ListTile(
                leading: Icon(
                  Icons.workspace_premium_outlined,
                  color: theme.colorScheme.secondary,
                ),
                title: Text(detail.certificateFee!.name),
                subtitle: detail.certificateFee!.description == null
                    ? null
                    : Text(detail.certificateFee!.description!),
                trailing: Text(
                  Formatters.money(detail.certificateFee!.amount),
                  style: theme.textTheme.titleSmall?.copyWith(
                    fontWeight: FontWeight.w800,
                  ),
                ),
              ),
            ),
          ),
        ],
        const SectionHeader(title: 'الدفعات'),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: detail.batches.isEmpty
              ? const _InlineNote(
                  message: 'لا توجد دفعات معلنة لهذه الدورة حتى الآن.',
                )
              : Column(
                  children: [
                    for (var i = 0; i < detail.batches.length; i++) ...[
                      if (i > 0) const SizedBox(height: 10),
                      _BatchCard(batch: detail.batches[i]),
                    ],
                  ],
                ),
        ),
        if (detail.partners.isNotEmpty) ...[
          const SectionHeader(title: 'الشركاء'),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Wrap(
              spacing: 8,
              runSpacing: 8,
              children: [
                for (final partner in detail.partners)
                  Chip(label: Text(partner.name)),
              ],
            ),
          ),
        ],
        const SizedBox(height: 20),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              Builder(
                builder: (context) {
                  final hasOpenBatch = detail.batches.any(
                    (batch) => batch.isAcceptingApplications,
                  );
                  return FilledButton.icon(
                    onPressed: hasOpenBatch
                        ? () => context.push('/courses/${detail.card.id}/apply')
                        : null,
                    icon: const Icon(Icons.app_registration_outlined),
                    label: Text(
                      hasOpenBatch
                          ? 'التسجيل في الدورة'
                          : 'لا توجد دفعة مفتوحة للتسجيل',
                    ),
                  );
                },
              ),
              const SizedBox(height: 8),
              Text(
                'التسجيل متاح للطلاب المسجّلين في البوابة. سيتم استخدام بيانات حسابك ولن تحتاج لإدخالها مرة أخرى.',
                textAlign: TextAlign.center,
                style: theme.textTheme.bodySmall?.copyWith(
                  color: const Color(0xFF64748B),
                ),
              ),
            ],
          ),
        ),
      ],
    );
  }
}

class _TextSection extends StatelessWidget {
  const _TextSection({required this.title, required this.body});

  final String title;
  final String body;

  @override
  Widget build(BuildContext context) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        SectionHeader(title: title),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: Text(
            body,
            style: Theme.of(context).textTheme.bodyMedium
                ?.copyWith(height: 1.7),
          ),
        ),
      ],
    );
  }
}

class _BatchCard extends StatelessWidget {
  const _BatchCard({required this.batch});

  final CourseBatch batch;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final open = batch.isAcceptingApplications && !batch.isFull;

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Expanded(
                  child: Text(
                    batch.displayName,
                    style: theme.textTheme.titleSmall?.copyWith(
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                ),
                Container(
                  padding: const EdgeInsets.symmetric(
                    horizontal: 10,
                    vertical: 3,
                  ),
                  decoration: BoxDecoration(
                    color: open
                        ? const Color(0xFFE7F7EE)
                        : const Color(0xFFF1F5F9),
                    borderRadius: BorderRadius.circular(20),
                  ),
                  child: Text(
                    open ? 'التسجيل متاح' : 'التسجيل مغلق',
                    style: theme.textTheme.labelSmall?.copyWith(
                      color: open
                          ? const Color(0xFF15803D)
                          : const Color(0xFF64748B),
                      fontWeight: FontWeight.w700,
                    ),
                  ),
                ),
              ],
            ),
            if (batch.code != null) ...[
              const SizedBox(height: 2),
              Text(
                batch.code!,
                style: theme.textTheme.labelSmall?.copyWith(
                  color: const Color(0xFF94A3B8),
                ),
              ),
            ],
            const SizedBox(height: 10),
            Wrap(
              spacing: 12,
              runSpacing: 6,
              children: [
                _BatchMeta(
                  icon: Icons.event_outlined,
                  label:
                      '${Formatters.shortDate(batch.startDate)} — ${Formatters.shortDate(batch.endDate)}',
                ),
                _BatchMeta(
                  icon: Icons.local_shipping_outlined,
                  label: batch.deliveryLabel,
                ),
                _BatchMeta(
                  icon: Icons.event_seat_outlined,
                  label: batch.seatsLabel,
                ),
                if (batch.location != null)
                  _BatchMeta(
                    icon: Icons.place_outlined,
                    label: batch.location!,
                  ),
              ],
            ),
            if (batch.schedule != null) ...[
              const SizedBox(height: 6),
              _BatchMeta(icon: Icons.schedule_outlined, label: batch.schedule!),
            ],
            const SizedBox(height: 10),
            Row(
              children: [
                Text(
                  batch.price == null
                      ? 'السعر عند الطلب'
                      : Formatters.money(batch.price),
                  style: theme.textTheme.titleSmall?.copyWith(
                    color: theme.colorScheme.primary,
                    fontWeight: FontWeight.w800,
                  ),
                ),
                const Spacer(),
                Text(
                  batch.isFull ? 'الدفعة مكتملة' : 'مقاعد محدودة',
                  style: theme.textTheme.labelSmall?.copyWith(
                    color: const Color(0xFF64748B),
                  ),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

class _BatchMeta extends StatelessWidget {
  const _BatchMeta({required this.icon, required this.label});

  final IconData icon;
  final String label;

  @override
  Widget build(BuildContext context) {
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        Icon(icon, size: 14, color: const Color(0xFF94A3B8)),
        const SizedBox(width: 4),
        Text(
          label,
          style: Theme.of(context).textTheme.labelSmall
              ?.copyWith(color: const Color(0xFF475569)),
        ),
      ],
    );
  }
}

class _InlineNote extends StatelessWidget {
  const _InlineNote({required this.message});

  final String message;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(
        color: const Color(0xFFF1F5F9),
        borderRadius: BorderRadius.circular(14),
      ),
      child: Text(
        message,
        style: theme.textTheme.bodySmall?.copyWith(
          color: const Color(0xFF475569),
        ),
      ),
    );
  }
}
