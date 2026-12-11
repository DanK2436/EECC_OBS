import 'package:flutter/material.dart';
import 'package:intl/intl.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import '../../constants/colors.dart';
import '../../services/content_engagement_service.dart';

class ContentCommentsPanel extends StatefulWidget {
  final String contentType;
  final String contentId;
  final String contentTitle;

  const ContentCommentsPanel({
    super.key,
    required this.contentType,
    required this.contentId,
    required this.contentTitle,
  });

  static Future<void> showSheet(
    BuildContext context, {
    required String contentType,
    required String contentId,
    required String contentTitle,
  }) {
    return showModalBottomSheet(
      context: context,
      isScrollControlled: true,
      backgroundColor: EeccColors.surface,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(20)),
      ),
      builder: (_) => SizedBox(
        height: MediaQuery.of(context).size.height * 0.72,
        child: Column(
          children: [
            const SizedBox(height: 10),
            Container(
              width: 40,
              height: 4,
              decoration: BoxDecoration(
                color: EeccColors.border,
                borderRadius: BorderRadius.circular(2),
              ),
            ),
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 4),
              child: Row(
                children: [
                  const Icon(Icons.comment_outlined, color: EeccColors.primary),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(
                      'Commentaires • $contentTitle',
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 15),
                    ),
                  ),
                ],
              ),
            ),
            const Divider(height: 1),
            Expanded(
              child: ContentCommentsPanel(
                contentType: contentType,
                contentId: contentId,
                contentTitle: contentTitle,
              ),
            ),
          ],
        ),
      ),
    );
  }

  @override
  State<ContentCommentsPanel> createState() => _ContentCommentsPanelState();
}

class _ContentCommentsPanelState extends State<ContentCommentsPanel> {
  final ContentEngagementService _engagement = ContentEngagementService();
  final TextEditingController _controller = TextEditingController();
  List<ContentCommentItem> _comments = [];
  bool _loading = true;
  bool _sending = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final list = await _engagement.getComments(widget.contentType, widget.contentId);
    if (mounted) {
      setState(() {
        _comments = list;
        _loading = false;
      });
    }
  }

  Future<void> _submit() async {
    final text = _controller.text.trim();
    if (text.isEmpty) return;

    if (Supabase.instance.client.auth.currentUser == null) {
      ScaffoldMessenger.of(context).showSnackBar(
        const SnackBar(content: Text('Connectez-vous depuis votre profil pour commenter.')),
      );
      return;
    }

    setState(() => _sending = true);
    try {
      final created = await _engagement.postComment(
        contentType: widget.contentType,
        contentId: widget.contentId,
        contentTitle: widget.contentTitle,
        commentText: text,
      );
      if (created != null && mounted) {
        _controller.clear();
        setState(() => _comments.insert(0, created));
      }
    } catch (e) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(content: Text(e.toString()), backgroundColor: EeccColors.danger),
        );
      }
    } finally {
      if (mounted) setState(() => _sending = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Column(
      children: [
        Expanded(
          child: _loading
              ? const Center(child: CircularProgressIndicator(color: EeccColors.primary))
              : _comments.isEmpty
                  ? const Center(
                      child: Text(
                        'Aucun commentaire pour l\'instant. Soyez le premier !',
                        style: TextStyle(color: EeccColors.textSecondary, fontSize: 13),
                      ),
                    )
                  : ListView.separated(
                      padding: const EdgeInsets.all(14),
                      itemCount: _comments.length,
                      separatorBuilder: (_, __) => const SizedBox(height: 10),
                      itemBuilder: (_, i) {
                        final c = _comments[i];
                        return Container(
                          padding: const EdgeInsets.all(12),
                          decoration: BoxDecoration(
                            color: EeccColors.background,
                            borderRadius: BorderRadius.circular(12),
                            border: Border.all(color: EeccColors.border),
                          ),
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Row(
                                children: [
                                  Text(
                                    c.authorName,
                                    style: const TextStyle(
                                      fontWeight: FontWeight.bold,
                                      fontSize: 13,
                                      color: EeccColors.primary,
                                    ),
                                  ),
                                  const Spacer(),
                                  Text(
                                    DateFormat('dd/MM HH:mm').format(c.createdAt.toLocal()),
                                    style: const TextStyle(fontSize: 11, color: EeccColors.textSecondary),
                                  ),
                                ],
                              ),
                              const SizedBox(height: 4),
                              Text(c.commentText, style: const TextStyle(fontSize: 13, height: 1.4)),
                            ],
                          ),
                        );
                      },
                    ),
        ),
        Container(
          padding: EdgeInsets.fromLTRB(12, 8, 12, MediaQuery.of(context).viewInsets.bottom + 10),
          decoration: const BoxDecoration(
            color: EeccColors.surface,
            border: Border(top: BorderSide(color: EeccColors.border)),
          ),
          child: Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _controller,
                  decoration: InputDecoration(
                    hintText: 'Écrire un commentaire édifiant...',
                    isDense: true,
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(24)),
                    contentPadding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
                  ),
                ),
              ),
              const SizedBox(width: 8),
              IconButton(
                onPressed: _sending ? null : _submit,
                icon: _sending
                    ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2))
                    : const Icon(Icons.send_rounded, color: EeccColors.primary),
              ),
            ],
          ),
        ),
      ],
    );
  }
}
